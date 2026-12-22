"""Tests fuer die Korrekturen im Hauptteil des Agenten (rechner-agent.py, C1 bis C14 der Pruefung vom 13.12.2026).
Kein Netz, kein echtes Signal, kein Paket: Sockets, Signale und Dateien sind ersetzt oder Wegwerfordner."""
import io
import json
import os
import shutil
import tempfile
import threading
import unittest
from unittest import mock

import test_actions
import test_wol
from test_host import agent


class StopLoop(Exception):
    pass


class FakeWs:
    """Ein WebSocket, der die Rahmen der Reihe nach liefert und dann die Verbindung beendet."""

    def __init__(self, frames):
        self.frames = list(frames)
        self.sent = []

    def send_text(self, text):
        self.sent.append(text)

    def recv(self, limit):
        if not self.frames:
            raise OSError("zu Ende")
        return self.frames.pop(0)

    def close(self):
        pass


class SessionFrameTests(unittest.TestCase):
    """C1: ein Rahmen, der kein Objekt ist, und zu tief verschachteltes JSON beenden weder den Link-Thread noch den Prozess."""

    def link(self):
        return agent.Link({"server": "http://127.0.0.1:1", "token": "jat_x", "allow_http": True}, handler=agent.host_api, hello=lambda: {}, transfers=False)

    def session(self, frames):
        link = self.link()
        seen = []
        link.on_text = seen.append
        with mock.patch.object(agent.WsClient, "connect", return_value=FakeWs(frames)):
            with self.assertRaises(OSError):
                link.session()
        return seen

    def test_a_frame_that_is_not_an_object_is_dropped_and_the_next_one_still_arrives(self):
        frames = [(1, b"5"), (1, b"[1,2]"), (1, b"null"), (1, b'"text"'), (1, b'{"t":"welcome","server":"x"}')]
        self.assertEqual(self.session(frames), [{"t": "welcome", "server": "x"}])

    def test_deeply_nested_json_ends_the_session_but_the_run_loop_survives(self):
        link = self.link()
        deep = b"[" * 200000
        with mock.patch.object(agent.WsClient, "connect", return_value=FakeWs([(1, deep)])), mock.patch.object(agent, "write_status", lambda *a, **k: None), \
                mock.patch.object(agent.time, "sleep", side_effect=StopLoop):
            with self.assertRaises(StopLoop):                 # erreicht: die Schleife hat den Fehler gefangen und wartet vor dem Neuverbinden
                link.run()
        self.assertNotEqual(link.last_error, "")


class WolRateTests(test_wol.WolBase):
    """C2 und C3: eine Sperre fuer alle fremden MACs (kein Wachstum), die Zeit wird beim Pruefen vorgemerkt."""
    ANY = test_wol.FILE + "wol-any\n"

    def test_all_macs_outside_the_file_share_one_wait_and_the_table_does_not_grow(self):
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:30"}, text=self.ANY)[0], 200)
        for n in range(0x40, 0x70):
            self.clock[0] += 0.01
            self.assertEqual(self.send({"mac": "00:00:5e:00:53:%02x" % n}, text=self.ANY)[0], 429)
        self.assertEqual(len(agent._WOL_LAST), 1)
        self.clock[0] += 5
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:31"}, text=self.ANY)[0], 200)
        self.assertEqual(len(agent._WOL_LAST), 1)

    def test_a_target_of_the_file_keeps_its_own_wait_beside_the_shared_one(self):
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:30"}, text=self.ANY)[0], 200)
        self.assertEqual(self.send({"target": "nas"}, text=self.ANY)[0], 200)
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:20"}, text=self.ANY)[0], 429)

    def test_a_second_call_during_the_send_is_refused_because_the_time_is_taken_at_the_check(self):
        inner = []
        outer = self

        class Reentrant(test_wol.FakeSocket):
            def sendto(self, data, addr):
                if not inner:
                    inner.append(outer.send({"target": "nas"}))           # ein gleichzeitiger zweiter Aufruf, waehrend das erste Paket noch geht
                super().sendto(data, addr)
        status, body = self.send({"target": "nas"}, factory=Reentrant)
        self.assertEqual(status, 200)
        self.assertEqual((inner[0][0], inner[0][1]["error"]), (429, "rate_limited"))
        self.assertEqual(len([s for s in test_wol.FakeSocket.made if s.sent]), 1)        # genau ein Paket ging hinaus

    def test_two_threads_send_one_packet(self):
        gate = threading.Barrier(2)
        results = []

        def call():
            gate.wait(5)
            results.append(self.send({"target": "nas"})[0])
        threads = [threading.Thread(target=call) for _ in range(2)]
        for t in threads:
            t.start()
        for t in threads:
            t.join(10)
        self.assertEqual(sorted(results), [200, 429])

    def test_a_failed_send_gives_the_reservation_back(self):
        class Failing(test_wol.FakeSocket):
            def sendto(self, data, addr):
                raise OSError("Network is unreachable")
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:30"}, text=self.ANY, factory=Failing)[0], 500)
        self.assertEqual(agent._WOL_LAST, {})
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:30"}, text=self.ANY)[0], 200)


class WolNetworkTests(test_wol.WolBase):
    """C4: eine Karte in einer Bruecke (Proxmox) nimmt die Adressen der Bruecke. C5: ein Ziel ohne BROADCAST geht je eigenem Netz hinaus."""

    def bridged(self, extra=None):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        test_wol.fake_sys(root, {"eno1": {"mac": "00:00:5e:00:53:0a"}, "vmbr0": {"mac": "00:00:5e:00:53:0a", "bridge": True}, "eno2": {"mac": "00:00:5e:00:53:0c"}})
        os.symlink("../vmbr0", os.path.join(root, "class", "net", "eno1", "master"))
        return root

    def test_a_card_in_a_bridge_takes_the_addresses_of_the_bridge(self):
        root = self.bridged()
        addrs = [test_wol.addr("vmbr0", "192.0.2.10", 24), test_wol.addr("eno2", "198.51.100.5", 24)]
        got = agent.wol_networks(root, addrs)
        self.assertEqual(got, [{"iface": "vmbr0", "source": "192.0.2.10", "broadcast": "192.0.2.255"},
                               {"iface": "eno2", "source": "198.51.100.5", "broadcast": "198.51.100.255"}])

    def test_a_down_card_gives_no_bridge_address_and_a_bridge_without_a_member_is_ignored(self):
        root = self.bridged()
        with open(os.path.join(root, "class", "net", "eno1", "operstate"), "w") as f:
            f.write("down\n")
        self.assertEqual(agent.wol_networks(root, [test_wol.addr("vmbr0", "192.0.2.10", 24)]), [])
        os.unlink(os.path.join(root, "class", "net", "eno1", "master"))
        with open(os.path.join(root, "class", "net", "eno1", "operstate"), "w") as f:
            f.write("up\n")
        self.assertEqual(agent.wol_networks(root, [test_wol.addr("vmbr0", "192.0.2.10", 24)]), [])

    def test_a_master_that_is_no_bridge_is_not_followed_and_one_network_is_named_once(self):
        root = self.bridged()
        os.makedirs(os.path.join(root, "class", "net", "bond0"))
        os.unlink(os.path.join(root, "class", "net", "eno1", "master"))
        os.symlink("../bond0", os.path.join(root, "class", "net", "eno1", "master"))
        self.assertIsNone(agent.nic_bridge("eno1", root))
        os.unlink(os.path.join(root, "class", "net", "eno1", "master"))
        os.symlink("../vmbr0", os.path.join(root, "class", "net", "eno1", "master"))
        os.symlink("../vmbr0", os.path.join(root, "class", "net", "eno2", "master"))                # zwei Karten in einer Bruecke
        got = agent.wol_networks(root, [test_wol.addr("vmbr0", "192.0.2.10", 24)])
        self.assertEqual(got, [{"iface": "vmbr0", "source": "192.0.2.10", "broadcast": "192.0.2.255"}])

    def test_wol_any_reaches_the_bridge_network(self):
        root = self.bridged()
        with mock.patch.object(agent, "SYSFS", root), mock.patch.object(agent, "read_addresses", lambda proc="/proc": [test_wol.addr("vmbr0", "192.0.2.10", 24)]):
            status, body = self.send({"mac": "00:00:5e:00:53:30"}, text=test_wol.FILE + "wol-any\n")
        self.assertEqual(status, 200)
        self.assertEqual(body["to"], [{"iface": "vmbr0", "to": "192.0.2.255"}, {"iface": "vmbr0", "to": "255.255.255.255"}])

    def test_a_file_target_without_broadcast_goes_through_each_own_network_not_an_unbound_socket(self):
        status, body = self.send({"target": "pc"})
        self.assertEqual((status, body), (200, {"sent": True, "target": "pc", "mac": "00:00:5e:00:53:21"}))
        self.assertTrue(all(s.bound is not None for s in test_wol.FakeSocket.made))                  # jeder Socket ist an die Adresse einer Karte gebunden
        self.assertEqual({a for _, a in test_wol.sent_of()} & {("192.0.2.255", 9), ("198.51.100.127", 9)}, {("192.0.2.255", 9), ("198.51.100.127", 9)})
        self.assertTrue(all(d == agent.wol_packet("00:00:5e:00:53:21") for s in test_wol.FakeSocket.made for d, _ in s.sent))

    def test_a_file_target_with_its_own_broadcast_still_uses_one_plain_send(self):
        self.send({"target": "nas"})
        (s,) = test_wol.FakeSocket.made
        self.assertEqual((s.bound, s.sent[0][1]), (None, ("192.0.2.255", 9)))

    def test_a_target_without_broadcast_and_without_any_send_is_500_and_free_again(self):
        class Failing(test_wol.FakeSocket):
            def sendto(self, data, addr):
                raise OSError("Network is unreachable")
        self.assertEqual(self.send({"target": "pc"}, factory=Failing), (500, {"error": "failed"}))
        self.assertEqual(self.send({"target": "pc"})[0], 200)


class PermissionWolTests(unittest.TestCase):
    """C6: das Recht wol gibt nur das einzelne Wort oder eine Zeile frei, die parse_wol_targets annimmt."""

    def test_a_good_line_or_the_bare_word_grants_wol(self):
        self.assertEqual(agent.parse_permissions("wol nas 00:00:5e:00:53:20 192.0.2.255\n"), {"wol"})
        self.assertEqual(agent.parse_permissions("wol\tnas 00:00:5E:00:53:20\n"), {"wol"})
        self.assertEqual(agent.parse_permissions("wol # alle\n"), {"wol"})
        self.assertEqual(agent.parse_permissions("updates\nwol\n"), {"updates", "wol"})

    def test_a_broken_wol_line_grants_nothing(self):
        for text in ("wol nas\n", "wol nas 00:00:5e:00:53\n", "wol nas zz:zz:zz:zz:zz:zz\n", "wol a! 00:00:5e:00:53:20\n", "wol nas 00:00:5e:00:53:20 999.1.1.1\n",
                     "wol nas 00:00:5e:00:53:20 192.0.2.255 extra\n", "wol nas 00:00:5e:00:53:20 192.0.2.255\x00\n", "wolf nas 00:00:5e:00:53:20\n", "wol-any\n"):
            self.assertNotIn("wol", agent.parse_permissions(text), repr(text))

    def test_the_words_still_work_and_a_good_line_beside_a_broken_one_grants(self):
        self.assertEqual(agent.parse_permissions("wol-any\nwol bad\n"), {"wol-any"})
        self.assertEqual(agent.parse_permissions("wol bad\nwol nas 00:00:5e:00:53:20\n"), {"wol"})

    def test_a_broken_line_adds_no_warning_noise_to_the_permission_check(self):
        with self.assertNoLogs(agent.log, "WARNING"):
            agent.parse_permissions("wol bad\n")


class PermissionFileTests(unittest.TestCase):
    """C7: die Rechte-Datei wird einmal geoeffnet (ohne Link), geprueft wird dieser Deskriptor, gelesen wird aus ihm."""

    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.dir, True)
        self.path = os.path.join(self.dir, "permissions")
        self.me = (os.getuid(),)

    def put(self, text, mode=0o644, path=None):
        with open(path or self.path, "w") as f:
            f.write(text)
        os.chmod(path or self.path, mode)

    def test_a_good_file_is_read_and_no_descriptor_is_left_open(self):
        self.put("updates\nlogs\n")
        before = len(os.listdir("/proc/self/fd"))
        self.assertEqual(agent.read_permission_text(self.path, self.me), "updates\nlogs\n")
        self.assertEqual(agent.read_permission_text(self.path, (os.getuid() + 1,)), "")
        self.assertEqual(len(os.listdir("/proc/self/fd")), before)

    def test_a_link_is_never_followed_even_to_a_good_file(self):
        real = os.path.join(self.dir, "real")
        self.put("updates\n", path=real)
        os.symlink(real, self.path)
        self.assertEqual(agent.read_permission_text(self.path, self.me), "")

    def test_only_the_descriptor_is_checked_there_is_no_second_look_at_the_name(self):
        self.put("updates\n")
        with mock.patch.object(agent.os, "stat", side_effect=AssertionError("os.stat")), mock.patch.object(agent, "read_text", side_effect=AssertionError("read_text")):
            self.assertEqual(agent.read_permission_text(self.path, self.me), "updates\n")

    def test_the_checks_apply_to_the_opened_file(self):
        self.put("updates\n", 0o664)
        self.assertEqual(agent.read_permission_text(self.path, self.me), "")             # fuer die Gruppe beschreibbar
        os.chmod(self.path, 0o644)
        self.assertEqual(agent.read_permission_text(self.path, self.me), "updates\n")

    def test_a_fifo_and_a_directory_are_refused_without_waiting(self):
        fifo = os.path.join(self.dir, "fifo")
        os.mkfifo(fifo)
        result = []
        t = threading.Thread(target=lambda: result.append(agent.read_permission_text(fifo, self.me)), daemon=True)
        t.start()
        t.join(5)
        self.assertEqual(result, [""])
        self.assertEqual(agent.read_permission_text(self.dir, self.me), "")

    def test_no_file_and_a_long_file(self):
        self.assertEqual(agent.read_permission_text(self.path, self.me), "")
        self.put("# " + "x" * 6000 + "\n")
        self.assertEqual(len(agent.read_permission_text(self.path, self.me)), 4096)


class OldFlagsTests(unittest.TestCase):
    """C8: --allow-updates und --allow-reboot des Agenten gibt es nicht mehr; Rechte kommen nur aus der Datei (der Installer schreibt sie)."""

    def test_the_flags_are_unknown_and_the_namespace_has_no_trace(self):
        import io
        for flag in ("--allow-updates", "--allow-reboot"):
            with self.assertRaises(SystemExit), mock.patch("sys.stderr", io.StringIO()):
                agent.parse_args([flag])
        ns = agent.parse_args(["--host"])
        self.assertFalse(hasattr(ns, "allow_updates") or hasattr(ns, "allow_reboot"))
        self.assertFalse(hasattr(agent.ARGS, "allow_updates") or hasattr(agent.ARGS, "allow_reboot"))
        with open(os.path.join(os.path.dirname(agent.__file__), "rechner-agent.py"), encoding="utf-8") as f:
            self.assertNotIn("allow_updates", f.read())

    def test_permissions_takes_nothing_from_the_command_line(self):
        with mock.patch.object(agent, "read_permissions", lambda *a, **k: {"logs"}), mock.patch.object(agent, "ARGS", agent.argparse.Namespace(allow_updates=True, allow_reboot=True)):
            self.assertEqual(agent.permissions(), {"logs"})


class UpdateBusyTests(unittest.TestCase):
    """C9: eine Aktualisierung beginnt nicht, solange eine Schreib-Aktion laeuft (der Neustart wuerde sie beenden)."""

    class Jobs:
        def snapshot(self):
            return [{"state": "running", "job": "a" * 32, "action": "updates.install"}]

    def setUp(self):
        self.lock = threading.Lock()
        self.replies, self.applied, self.restarted = [], [], []
        self.link = agent.Link({"server": "http://127.0.0.1:1", "token": "jat_x", "allow_http": True}, handler=agent.host_api, restart=lambda: self.restarted.append(self.lock.locked()), transfers=False)
        self.link.reply = lambda id, status, body: self.replies.append((id, status, body))
        for m in (mock.patch.object(agent, "WRITE_LOCK", self.lock), mock.patch.object(agent, "job_store", lambda: self.Jobs()),
                  mock.patch.object(agent, "apply_update", lambda *a, **k: (self.applied.append(1), ("9.9.9", True))[1]), mock.patch.object(agent.time, "sleep", lambda s: None)):
            m.start()
            self.addCleanup(m.stop)

    def test_while_an_action_runs_the_update_is_refused_with_busy_and_nothing_is_replaced(self):
        self.lock.acquire()
        self.link.do_update(5, {"path": "/x"})
        self.assertEqual(self.replies, [(5, 409, {"error": "busy", "job": "a" * 32, "action": "updates.install"})])
        self.assertEqual((self.applied, self.restarted), ([], []))
        self.assertTrue(self.lock.locked())                      # die Sperre der Aktion bleibt unberuehrt
        self.assertTrue(self.link.updating.acquire(blocking=False))          # und die Aktualisierungs-Sperre ist wieder frei
        self.link.updating.release()

    def test_when_idle_the_update_runs_holds_the_lock_until_the_restart_and_frees_it_after(self):
        self.link.do_update(6, {"path": "/x"})
        self.assertEqual(self.replies, [(6, 200, {"ok": True, "version": "9.9.9", "restarting": True})])
        self.assertEqual((self.applied, self.restarted), ([1], [True]))           # beim Neustart war die Sperre noch gehalten
        self.assertFalse(self.lock.locked())

    def test_the_desktop_path_keeps_the_lock_until_the_restart_fails(self):
        self.link.restart = None
        idle = []
        with mock.patch.object(agent, "GLib", create=True) as glib, mock.patch.object(agent, "restart_agent", lambda: idle.append("tried") or False):
            glib.idle_add.side_effect = lambda fn: idle.append(fn)
            self.link.do_update(10, {"path": "/x"})
            self.assertEqual(self.replies[-1][:2], (10, 200))
            self.assertTrue(self.lock.locked())                    # der Neustart steht aus: keine Aktion darf dazwischen beginnen
            self.assertTrue(self.link.updating.acquire(blocking=False))
            self.link.updating.release()
            self.assertEqual(len(idle), 1)
            self.assertIs(idle[0], agent.restart_desktop)
            self.assertFalse(idle[0]())                            # der Neustart misslingt: erst jetzt frei
        self.assertEqual(idle[1:], ["tried"])
        self.assertFalse(self.lock.locked())

    def test_an_action_cannot_start_during_the_update(self):
        seen = []
        orig = agent.apply_update
        with mock.patch.object(agent, "apply_update", lambda *a, **k: (seen.append(self.lock.acquire(blocking=False)), orig(*a, **k))[1]):
            self.link.do_update(7, {"path": "/x"})
        self.assertEqual(seen, [False])

    def test_a_refused_or_failed_update_frees_the_lock(self):
        with mock.patch.object(agent, "apply_update", side_effect=agent.UpdateError(409, "alt")):
            self.link.do_update(8, {"path": "/x"})
        self.assertEqual(self.replies[-1][1], 409)
        with mock.patch.object(agent, "apply_update", side_effect=OSError(13, "no")):
            self.link.do_update(9, {"path": "/x"})
        self.assertEqual(self.replies[-1][1], 500)
        self.assertFalse(self.lock.locked())
        self.assertTrue(self.link.updating.acquire(blocking=False))


class UpdateVersionTests(unittest.TestCase):
    """C10: die Version der Anweisung muss ganz eine Version sein, bevor etwas geladen wird."""

    def test_a_version_with_a_tail_is_refused_before_anything_is_fetched(self):
        sha = "0" * 64
        for version in ("9.9.9+x", "9.9.9 ", "9.9.9\n", "9.9", "9.9.9.1", "v9.9.9", "9.9.9-rc1", "٩.٩.٩", "", None, 9, ["9.9.9"], "9.9.9\x00"):
            with mock.patch.object(agent, "fetch_verified", side_effect=AssertionError("fetch")) as fetch, mock.patch.object(agent, "update_url", side_effect=AssertionError("url")):
                with self.assertRaises(agent.UpdateError, msg=repr(version)) as cm:
                    agent.apply_update("http://127.0.0.1:1", {"path": "/agent-files/rechner-agent.py", "sha256": sha, "version": version}, script="/nonexistent/x.py", allow_http=True, current="0.1.0")
                self.assertEqual(cm.exception.status, 400)
                fetch.assert_not_called()

    def test_a_clean_version_goes_on_to_the_fetch(self):
        with mock.patch.object(agent, "fetch_verified", side_effect=agent.UpdateError(502, "stop")) as fetch:
            with self.assertRaises(agent.UpdateError) as cm:
                agent.apply_update("http://127.0.0.1:1", {"path": "/agent-files/rechner-agent.py", "sha256": "0" * 64, "version": "99.0.1"}, script="/nonexistent/x.py", allow_http=True, current="0.1.0")
        self.assertEqual(cm.exception.status, 502)
        fetch.assert_called_once()


class CancelTests(unittest.TestCase):
    """C11: cancel merkt sich nur die Nummer eines laufenden Abrufs oder bricht die laufende Uebertragung ab; sonst nichts."""

    def link(self):
        link = agent.Link({"server": "http://127.0.0.1:1", "token": "jat_x"}, handler=agent.api, transfers=True)
        link.replies = []
        link.reply = lambda id, status, body: link.replies.append((id, status, body))
        return link

    def test_cancels_of_unknown_numbers_leave_no_trace(self):
        link = self.link()
        for n in range(1000):
            link.on_text({"t": "cancel", "id": n})
        self.assertEqual((link.cancelled, link.pulls), (set(), set()))

    def test_a_cancel_of_the_current_put_aborts_it_and_other_numbers_do_not(self):
        link = self.link()
        aborted = []
        link.put = {"id": 7}
        link.abort_put = lambda: aborted.append(1)
        link.on_text({"t": "cancel", "id": 8})
        self.assertEqual(aborted, [])
        link.on_text({"t": "cancel", "id": 7})
        self.assertEqual((aborted, link.cancelled), ([1], set()))

    def test_a_cancel_of_a_running_pull_stops_it_between_frames_and_the_sets_are_cleaned(self):
        link = self.link()
        data = b"x" * (agent.CHUNK * 3)
        frames = []

        class Ws:
            def send_frame(self, op, payload):
                frames.append(len(payload))
                link.on_text({"t": "cancel", "id": 11})          # der Server bricht nach dem ersten Stueck ab

        link.ws = Ws()
        link.send = lambda obj: None
        link.pulls.add(11)
        with mock.patch.object(agent, "ask_clipboard_image", lambda: (200, data)):
            link.do_pull(11, agent.MAX_IMAGE)
        self.assertEqual(len(frames), 1)
        self.assertEqual((link.cancelled, link.pulls), (set(), set()))
        self.assertEqual(link.replies, [])

    def test_a_pull_that_ends_normally_or_fails_leaves_nothing_behind(self):
        link = self.link()
        link.ws, link.send = mock.Mock(), (lambda obj: None)
        for answer in ((200, b"abc"), (204, None), (500, "kein Bild")):
            link.pulls.add(12)
            with mock.patch.object(agent, "ask_clipboard_image", lambda a=answer: a):
                link.do_pull(12, agent.MAX_IMAGE)
            self.assertEqual((link.cancelled, link.pulls), (set(), set()))

    def test_check_and_add_of_a_cancel_and_the_cleanup_cannot_interleave(self):
        link = self.link()
        link.pulls.add(21)
        link.pull_lock.acquire()
        t = threading.Thread(target=lambda: link.on_text({"t": "cancel", "id": 21}), daemon=True)
        t.start()
        t.join(0.2)
        self.assertTrue(t.is_alive())                                  # der Abbruch wartet auf die Sperre des Aufraeumens
        self.assertEqual(link.cancelled, set())
        link.pulls.discard(21)                                         # das Aufraeumen des Abrufs (unter der Sperre) ...
        link.pull_lock.release()
        t.join(5)
        self.assertEqual((link.cancelled, link.pulls), (set(), set()))     # ... der Abbruch sieht danach die Nummer nicht mehr: nichts bleibt liegen

    def test_a_pull_refused_for_too_many_workers_is_not_remembered(self):
        link = self.link()
        for _ in range(6):
            link.workers.acquire()
        link.on_text({"t": "pull", "id": 13})
        self.assertEqual((link.pulls, link.replies[-1][:2]), (set(), (13, 429)))
        link.on_text({"t": "cancel", "id": 13})
        self.assertEqual(link.cancelled, set())


class LocalSocketBodyTests(unittest.TestCase):
    """C12: die Laenge des Rumpfs am lokalen Socket wird im try gelesen; negativ, unlesbar oder ueber 8192 Byte wird abgelehnt."""

    def handler(self, length, raw=b"", method="POST"):
        h = object.__new__(agent.Handler)
        h.headers = {} if length is None else {"Content-Length": length}
        h.rfile = io.BytesIO(raw)
        h.path = "/v1/mode"
        h.replies = []
        h.reply = lambda code, obj: h.replies.append((code, obj))
        return h

    def post(self, length, raw=b""):
        h = self.handler(length, raw)
        with mock.patch.object(agent, "api", lambda m, p, b: (200, {"body": b})) as api:
            h.do_POST()
        return h, api

    def test_a_good_body_reaches_the_api(self):
        h, _ = self.post("13", b'{"mode":"a"}\n')
        self.assertEqual(h.replies, [(200, {"body": {"mode": "a"}})])

    def test_no_length_means_an_empty_body_and_broken_json_too(self):
        self.assertEqual(self.post(None)[0].replies, [(200, {"body": {}})])
        self.assertEqual(self.post("3", b"{x}")[0].replies, [(200, {"body": {}})])
        self.assertEqual(self.post("20000", b"")[0].replies[0][0], 413)

    def test_a_length_that_is_not_a_number_or_negative_is_a_400_and_nothing_reaches_the_api(self):
        for length in ("abc", "-1", "-99999", "1e3", "0x10", "12 34"):
            h = self.handler(length, b"{}")
            with mock.patch.object(agent, "api", side_effect=AssertionError("api")):
                h.do_POST()
            self.assertEqual(h.replies, [(400, {"error": "ungueltig"})], length)

    def test_over_8192_is_refused_without_reading_and_8192_is_still_taken(self):
        h = self.handler("8193", b"x" * 9000)
        with mock.patch.object(agent, "api", side_effect=AssertionError("api")):
            h.do_POST()
        self.assertEqual(h.replies, [(413, {"error": "zu gross"})])
        self.assertEqual(h.rfile.tell(), 0)
        body = b'{"a":"' + b"x" * (8192 - 8) + b'"}'
        self.assertEqual(len(body), 8192)
        self.assertEqual(self.post("8192", body)[0].replies[0][0], 200)

    def test_deeply_nested_json_is_an_empty_body_not_a_crash(self):
        raw = b"[" * 100000
        self.assertEqual(self.post("8192", raw[:8192])[0].replies, [(200, {"body": {}})])


class CodeReTests(unittest.TestCase):
    """C13: ein Code oder Grund des Helfers gilt nur als Wort ohne Zeilenumbruch am Ende, an allen drei Stellen."""
    BAD = ("denied\n", "denied\r\n", "denied ", "Denied", "", "a" * 33, "a-b", "denied\nx")

    def test_the_shared_pattern(self):
        for ok in ("denied", "not_found", "a", "a" * 32, "_"):
            self.assertTrue(agent.CODE_RE.match(ok), ok)
        for bad in self.BAD:
            self.assertIsNone(agent.CODE_RE.match(bad), repr(bad))

    def test_from_helper_falls_back_for_a_code_with_a_line_break(self):
        status, body = agent.from_helper({"ok": False, "code": "denied"})
        self.assertEqual(body["error"], "denied")
        for bad in self.BAD:
            self.assertEqual(agent.from_helper({"ok": False, "code": bad})[1]["error"], "action_failed", repr(bad))

    def test_files_root_falls_back_for_a_code_with_a_line_break(self):
        with mock.patch.object(agent, "permissions", lambda args=None: {"files-root"}):
            for bad in self.BAD:
                with mock.patch.object(agent, "helper_call", lambda *a, **k: {"ok": False, "code": bad}):
                    self.assertEqual(agent.files_root("stat", {"path": "/x"}), (500, {"error": "failed"}), repr(bad))
            with mock.patch.object(agent, "helper_call", lambda *a, **k: {"ok": False, "code": "not_found"}):
                self.assertEqual(agent.files_root("stat", {"path": "/x"}), (404, {"error": "not_found"}))


class ProcessReasonTests(test_actions.AgentActionBase):
    rights = {"processes"}

    def test_a_reason_with_a_line_break_is_replaced(self):
        for n, reason in enumerate(("kernel_thread", "kernel_thread\n", "x" * 40)):
            self.rec.helper_reply = {"ok": False, "code": "refused", "reason": reason}
            status, res = self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job="%032x" % (n + 1))
            self.assertEqual((status, res["reason"]), (409, reason if n == 0 else "refused"))


class UnitHelperTests(unittest.TestCase):
    """C14: _unit(body) fuer act_service und act_logs_unit, wie _container fuer die Container."""

    def test_the_checks_in_their_order(self):
        for body in ({}, {"unit": 5}, {"unit": "x"}, {"unit": "-x.service"}, {"unit": "a.service\n"}, {"unit": "a b.service"}):
            self.assertEqual(agent._unit(body), (None, (400, {"error": "invalid_request", "field": "unit"})), repr(body))
        with mock.patch.object(agent, "systemd_running", lambda: False):
            self.assertEqual(agent._unit({"unit": "a.service"}), (None, (404, {"error": "unsupported"})))
        with mock.patch.object(agent, "systemd_running", lambda: True), mock.patch.object(agent, "known_units", lambda: None):
            self.assertEqual(agent._unit({"unit": "a.service"}), (None, (500, {"error": "systemctl_failed"})))
        with mock.patch.object(agent, "systemd_running", lambda: True), mock.patch.object(agent, "known_units", lambda: {"a.service": {}}):
            self.assertEqual(agent._unit({"unit": "b.service"}), (None, (404, {"error": "unknown_target"})))
            self.assertEqual(agent._unit({"unit": "a.service"}), ("a.service", None))

    def test_both_actions_use_it_and_keep_their_own_steps(self):
        calls = []
        ctx = mock.Mock()
        with mock.patch.object(agent, "_unit", lambda body: (None, (404, {"error": "unknown_target"}))), mock.patch.object(agent, "helper_call", side_effect=AssertionError("helper")):
            self.assertEqual(agent.act_service("stop")({"unit": "a.service"}, ctx), (404, {"error": "unknown_target"}))
            self.assertEqual(agent.act_logs_unit({"unit": "a.service"}, ctx), (404, {"error": "unknown_target"}))
        with mock.patch.object(agent, "_unit", lambda body: ("a.service", None)), mock.patch.object(agent, "protected_unit", lambda u: True), \
                mock.patch.object(agent, "helper_call", lambda req, *a, **k: calls.append(req) or {"ok": True}):
            self.assertEqual(agent.act_service("stop")({"unit": "a.service"}, ctx), (409, {"error": "protected_unit"}))
            self.assertEqual(calls, [])
            self.assertEqual(agent.act_service("start")({"unit": "a.service"}, ctx), (409, {"error": "protected_unit"}))      # jede Operation, auch start
            self.assertEqual(agent.act_logs_unit({"unit": "a.service", "lines": 50}, ctx)[0], 200)
        self.assertEqual(calls, [{"verb": "journal", "unit": "a.service", "lines": 50}])
        with mock.patch.object(agent, "_unit", lambda body: ("a.service", None)), mock.patch.object(agent, "helper_call", lambda req, *a, **k: calls.append(req) or {"ok": True}):
            self.assertEqual(agent.act_service("start")({"unit": "a.service"}, ctx)[0], 200)
        self.assertEqual(calls[-1], {"verb": "service", "op": "start", "unit": "a.service"})


class PullStartTests(unittest.TestCase):
    """Ein Abruf mit unbrauchbarem max laesst keine Nummer in pulls zurueck (die Umwandlung kommt vor dem Vormerken)."""

    def test_a_bad_max_is_a_400_and_leaves_nothing(self):
        link = agent.Link({"server": "http://127.0.0.1:1", "token": "jat_x"}, handler=agent.api, transfers=True)
        replies = []
        link.reply = lambda id, status, body: replies.append((id, status))
        with mock.patch.object(link, "background", side_effect=AssertionError("background")):
            for n, bad in enumerate(("x", [1], {"a": 1}, 1e999, "1.5")):
                link.on_text({"t": "pull", "id": n, "max": bad})
        self.assertEqual(replies, [(n, 400) for n in range(5)])
        self.assertEqual(link.pulls, set())

    def test_a_good_max_is_passed_on(self):
        link = agent.Link({"server": "http://127.0.0.1:1", "token": "jat_x"}, handler=agent.api, transfers=True)
        got = []
        link.background = lambda id, fn: (got.append(id), True)[1]
        link.on_text({"t": "pull", "id": 3, "max": 1000})
        link.on_text({"t": "pull", "id": 4})
        self.assertEqual((got, link.pulls), ([3, 4], {3, 4}))


if __name__ == "__main__":
    unittest.main()
