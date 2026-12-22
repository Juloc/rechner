"""Tests fuer die letzten Punkte des Tores (Agent 0.17.0): Installer-Pruefungen als Shell-Funktionen, Helfer und Agent mit Wegwerf-/proc, nie ein echtes Signal, kein root.
Der Installer selbst wird nie echt gestartet (nur Trockenlauf oder aus dem Skript geschnittene Funktionen)."""
import io
import json
import os
import socket
import threading
import unittest
from unittest import mock

import test_process_actions as tpa
from test_actions import agent, helper
from test_root_fixes import TmpCase, read, sh, shell_function


class RootNeedsOfADesktopReRunTests(TmpCase):                       # Punkt 2
    def check(self, mode="desktop", named="", words="", need_helper=0):
        body = 'DRY=0 UNINSTALL=0 IS_ROOT=0 FORCE_MODE="" ROLES="%s" NAMED_WORDS="%s" WORDS="%s" NEED_HELPER=%d DESK_USER="$(id -un)"\n' % (mode, named, words, need_helper)
        body += 'warn() { printf "warning: %s\\n" "$*" >&2; }\ndie() { printf "error: %s\\n" "$*" >&2; exit 1; }\n' + shell_function("check_root_needs")
        return sh(body + '\ncheck_root_needs\nprintf "NEED_HELPER=%s\\n" "$NEED_HELPER"')

    def test_a_word_named_in_this_run_needs_root(self):
        rc, out, err = self.check(named=" updates", words="updates", need_helper=1)
        self.assertNotEqual(rc, 0)
        self.assertIn("needs root for --allow", err)

    def test_a_word_carried_over_from_the_old_agent_needs_root_too(self):
        rc, out, err = self.check(named="  logs", words="logs", need_helper=1)
        self.assertNotEqual(rc, 0)
        self.assertIn("needs root for --allow", err)

    def test_words_read_back_from_the_file_keep_the_old_path(self):
        rc, out, err = self.check(named="  ", words="updates files-root", need_helper=1)
        self.assertEqual(rc, 0, err)
        self.assertEqual(out.count("note: not root"), 1)
        self.assertIn("updates files-root", out)
        self.assertIn("NEED_HELPER=0", out)                      # der Helfer wird nicht angefasst

    def test_no_word_at_all_says_nothing_and_a_host_agent_always_needs_root(self):
        rc, out, err = self.check(named="  ", words="", need_helper=0)
        self.assertEqual(rc, 0, err)
        self.assertNotIn("note:", out)
        rc, out, err = self.check(mode="host", named="  ", words="")
        self.assertNotEqual(rc, 0)
        self.assertIn("needs root", err)

    def test_without_root_a_run_for_both_sets_up_only_the_session_agent_and_says_so(self):
        rc, out, err = self.check(mode="host desktop", named="  ", words="")
        self.assertEqual(rc, 0, err)
        self.assertIn("only the session agent", err)

    def test_a_dry_run_is_not_checked(self):
        body = 'DRY=1 UNINSTALL=0 IS_ROOT=0 ROLES=host NAMED_WORDS="x" WORDS="x" NEED_HELPER=1\ndie() { exit 1; }\n'
        rc, out, err = sh(body + shell_function("check_root_needs") + '\ncheck_root_needs')
        self.assertEqual(rc, 0, err)


class InstallerPythonTests(TmpCase):                                 # Punkt 10: der Installer verlangt Python 3.9
    def dry_with(self, version_ok):
        from test_installer import run, SERVER, CODE
        os.makedirs(self.p("bin"), exist_ok=True)
        with open(self.p("bin", "python3"), "w") as f:                  # nur die Versionsfrage: Ausgang 0 (neu genug) oder 1; das Skript fragt mit "(3, 9)" im Text
            f.write('#!/bin/sh\ncase "$*" in *"(3, 9)"*) exit %d ;; *) exit 0 ;; esac\n' % (0 if version_ok else 1))
        os.chmod(self.p("bin", "python3"), 0o755)
        env = dict(os.environ, PATH=self.p("bin") + os.pathsep + os.environ["PATH"])
        return run("--dry-run", "--host", "--server", SERVER, "--code", CODE, env=env)

    def test_python_older_than_3_9_is_refused(self):
        rc, out, err = self.dry_with(False)
        self.assertNotEqual(rc, 0)
        self.assertIn("older than 3.9", err)

    def test_a_new_enough_python_passes(self):
        rc, out, err = self.dry_with(True)
        self.assertEqual(rc, 0, err)

    def test_the_minimum_stands_once_as_3_9(self):
        text = read(os.path.join(os.path.dirname(__file__), "..", "install-agent.sh"))
        self.assertIn("sys.version_info >= (3, 9)", text)
        self.assertNotIn("(3, 8)", text)


class PeerRefusedTests(TmpCase):                                     # Punkt 9: der Agent spricht mit einem echten Socket; peer_refused des Helfers ist fuer ihn "Helfer nicht da"
    def serve_once(self, reply):
        path = self.p("h.sock")
        srv = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        srv.bind(path)
        srv.listen(1)
        self.addCleanup(srv.close)

        def run():
            c, _ = srv.accept()
            with c:
                c.makefile("rb").readline()
                c.sendall(json.dumps({"r": reply}).encode() + b"\n")
        t = threading.Thread(target=run, daemon=True)
        t.start()
        self.addCleanup(t.join, 5)
        return path

    def test_peer_refused_is_helper_unavailable(self):
        path = self.serve_once({"ok": False, "code": "peer_refused"})
        r = agent.helper_call({"verb": "apt.refresh"}, None, 5, path=path)
        self.assertIsNone(r)
        self.assertEqual(agent.from_helper(r), (503, {"error": "helper_unavailable"}))

    def test_another_answer_is_not_changed(self):
        path = self.serve_once({"ok": False, "code": "not_permitted"})
        self.assertEqual(agent.helper_call({"verb": "apt.refresh"}, None, 5, path=path), {"ok": False, "code": "not_permitted"})

    def test_the_agent_refuses_every_operation_on_its_own_units(self):
        ctx = mock.Mock()
        for unit in ("rechner-agent.service", "rechner-agent-helper@1.service", "rechner-agentx.service"):
            for op in ("start", "stop", "restart"):
                with mock.patch.object(agent, "_unit", lambda body, u=unit: (u, None)), mock.patch.object(agent, "helper_call", side_effect=AssertionError("helper")):
                    self.assertEqual(agent.act_service(op)({"unit": unit}, ctx), (409, {"error": "protected_unit"}), (op, unit))
        self.assertTrue(agent.protected_unit("rechner-agent.service"))
        self.assertFalse(agent.protected_unit("nginx.service"))


class LegacyUserTests(TmpCase):                                      # Punkt 8
    def run_dry(self, unit_text):
        from test_installer import run, SERVER, CODE
        legacy = self.p("legacy")
        os.makedirs(legacy, exist_ok=True)
        unit = self.p("julos-agent.service")
        if unit_text is not None:
            with open(unit, "w") as f:
                f.write(unit_text)
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE,
                           extra_env={"RECHNER_INSTALL_FAKE_LEGACY_ETC": legacy, "RECHNER_INSTALL_FAKE_LEGACY_HOST": "1", "RECHNER_INSTALL_FAKE_LEGACY_UNIT_FILE": unit})
        self.assertEqual(rc, 0, err)
        return out

    def test_the_account_comes_from_the_old_unit(self):
        out = self.run_dry("[Service]\nUser=old.agent\nExecStart=/x\n")
        self.assertIn("the user old.agent (userdel old.agent)", out)

    def test_no_unit_or_no_plain_name_falls_back_to_julos_agent(self):
        for text in (None, "[Service]\nExecStart=/x\n", "[Service]\nUser=root\n", "[Service]\nUser=a b;c\n", "[Service]\nUser=-x\n", "[Service]\nUser=.hidden\n"):
            out = self.run_dry(text)
            self.assertIn("the user julos-agent (userdel julos-agent)", out, text)

    def test_an_account_with_user_id_0_does_not_count(self):
        os.makedirs(self.p("bin"))
        with open(self.p("bin", "id"), "w") as f:
            f.write('#!/bin/sh\nif [ "$1" = -u ] && [ "$2" = fakeroot ]; then echo 0; else exec /usr/bin/id "$@"; fi\n')
        os.chmod(self.p("bin", "id"), 0o755)
        fn = shell_function("legacy_user")
        env = dict(os.environ, PATH=self.p("bin") + os.pathsep + os.environ["PATH"])
        unit = self.put("u.service", "[Service]\nUser=fakeroot\n")
        rc, out, err = sh('LEGACY_UNIT_FILE="%s"\n%s\nlegacy_user' % (unit, fn), env=env)
        self.assertEqual((rc, out), (0, "julos-agent"))


class SleepUnitsTests(unittest.TestCase):                            # Punkt 7
    def setUp(self):
        self.ran, self.words = [], {"services"}

        def run(argv, on_line, timeout):
            self.ran.append(argv)
            return 0, ["active"]
        self.h = helper.Helper(run=run, sleep=lambda s: None, permissions=lambda: set(self.words))

    def service(self, op, unit):
        return self.h.handle({"verb": "service", "op": op, "unit": unit}, lambda x: None)

    def test_the_sleep_units_need_the_word_reboot_like_the_power_units(self):
        units = ("systemd-suspend.service", "systemd-hibernate.service", "systemd-hybrid-sleep.service", "systemd-suspend-then-hibernate.service")
        for unit in units:
            for op in ("start", "stop", "restart"):
                self.assertEqual(self.service(op, unit), {"ok": False, "code": "not_permitted"}, (op, unit))
        self.assertEqual(self.ran, [])
        self.words = {"services", "reboot"}
        for unit in units:
            self.assertTrue(self.service("start", unit)["ok"], unit)
        self.assertEqual(len(self.ran), len(units) * 2)                                  # je Einheit start und is-active

    def test_a_look_alike_is_still_a_plain_service(self):
        self.assertTrue(self.service("restart", "systemd-suspend-x.service")["ok"])
        self.assertTrue(self.service("restart", "my-systemd-hibernate.service")["ok"])


class WordsTrustTests(TmpCase):                                      # Punkt 6: die Vertrauenspruefung von words_in_file (install-agent.sh)
    KNOWN = "updates reboot services docker logs disks files-root processes wol wol-any"

    def words(self, path, folder, fake_root=False):
        env = dict(os.environ)
        if fake_root:                                              # ein stat, das jeden Besitzer als root meldet (der Test laeuft nicht als root); Modus bleibt echt
            os.makedirs(self.p("bin"), exist_ok=True)
            with open(self.p("bin", "stat"), "w") as f:
                f.write('#!/bin/sh\nif [ "$1" = -c ] && [ "$2" = %u ]; then echo 0; else exec /usr/bin/stat "$@"; fi\n')
            os.chmod(self.p("bin", "stat"), 0o755)
            env["PATH"] = self.p("bin") + os.pathsep + env["PATH"]
        body = 'KNOWN_WORDS="%s"\nwarn() { printf "warning: %%s\\n" "$*" >&2; }\n%s\nwords_in_file "%s" "%s" 1 "x"' % (self.KNOWN, shell_function("words_in_file"), path, folder)
        return sh(body, env=env)

    def setUp(self):
        super().setUp()
        if os.getuid() == 0:
            self.skipTest("laeuft als root")
        os.makedirs(self.p("etc"))
        os.chmod(self.p("etc"), 0o755)

    def test_a_file_that_root_does_not_own_gives_no_word(self):
        f = self.put("etc/permissions", "updates\nlogs\n")
        os.chmod(f, 0o644)
        rc, out, err = self.words(f, self.p("etc"))
        self.assertEqual((rc, out), (0, ""))
        self.assertIn("not owned by root", err)

    def test_a_file_that_anyone_can_write_gives_no_word(self):
        f = self.put("etc/permissions", "updates\nlogs\n")
        os.chmod(f, 0o666)
        rc, out, err = self.words(f, self.p("etc"), fake_root=True)
        self.assertEqual((rc, out), (0, ""))
        self.assertIn("can be written by others", err)

    def test_a_folder_that_others_can_write_gives_no_word_and_a_safe_file_gives_its_words(self):
        f = self.put("etc/permissions", "updates # why\nwol x aa:bb:cc:dd:ee:ff\nbogus\nupdates\n")
        os.chmod(f, 0o644)
        os.chmod(self.p("etc"), 0o777)
        rc, out, err = self.words(f, self.p("etc"), fake_root=True)
        self.assertEqual((rc, out), (0, ""))
        os.chmod(self.p("etc"), 0o755)
        rc, out, err = self.words(f, self.p("etc"), fake_root=True)
        self.assertEqual((rc, out, err), (0, "updates wol", ""))                                   # jedes Wort einmal, Unbekanntes weg


class RealThreadIdTests(unittest.TestCase):                          # Punkt 4: pidfd_open ist NICHT ersetzt, das echte /proc wird gelesen
    def test_a_thread_id_is_refused_as_thread_before_pidfd_open(self):
        if not os.path.isdir("/proc/self/task") or not hasattr(threading, "get_native_id"):
            self.skipTest("kein /proc")
        stop, ready, tid = threading.Event(), threading.Event(), []

        def work():
            tid.append(threading.get_native_id())
            ready.set()
            stop.wait(30)
        t = threading.Thread(target=work, daemon=True)
        t.start()
        self.addCleanup(t.join, 5)
        self.addCleanup(stop.set)
        self.assertTrue(ready.wait(10))
        self.assertNotEqual(tid[0], os.getpid())
        sent, prio = mock.Mock(), mock.Mock()
        h = helper.Helper(run=tpa.boom, sleep=lambda s: None, permissions=lambda: {"processes"}, proc="/proc")
        with mock.patch.object(helper, "pidfd_send_signal", sent), mock.patch.object(os, "setpriority", prio):
            for op in ("term", "kill", "renice"):
                r = h.handle({"verb": "process", "op": op, "pid": tid[0], "start": 1, "nice": 5}, lambda x: None)
                self.assertEqual((r["ok"], r.get("code"), r.get("reason")), (False, "refused", "thread"), op)
        sent.assert_not_called()
        prio.assert_not_called()

    def test_a_pid_that_does_not_exist_is_still_gone(self):
        h = helper.Helper(run=tpa.boom, sleep=lambda s: None, permissions=lambda: {"processes"}, proc="/proc")
        r = h.handle({"verb": "process", "op": "term", "pid": 4194000, "start": 1}, lambda x: None)
        self.assertIn(r["code"], ("gone", "refused"))
        self.assertNotEqual(r.get("reason"), "thread")


class RequirePeerTests(unittest.TestCase):                           # Punkt 5
    def serve(self, **kw):
        ran = []
        h = helper.Helper(run=lambda argv, on_line, t: (ran.append(argv), (0, ["ok"]))[1], sleep=lambda s: None, permissions=lambda: {"updates"}, agent_uid=os.getuid())
        out = io.BytesIO()
        helper.serve(io.BytesIO(b'{"verb":"apt.refresh"}\n'), out, h, **kw)
        return json.loads(out.getvalue().splitlines()[-1])["r"], ran

    def test_a_stream_without_credentials_is_refused_when_the_peer_is_required(self):
        r, ran = self.serve(require_peer=True)
        self.assertEqual(r, {"ok": False, "code": "peer_refused"})
        self.assertEqual(ran, [])

    def test_tests_with_bytesio_still_work_without_it(self):
        r, ran = self.serve(require_peer=False)
        self.assertTrue(r["ok"])
        self.assertEqual(len(ran), 1)

    def test_a_credential_that_cannot_be_read_counts_as_none(self):
        with mock.patch.object(helper, "peer_cred", return_value=None):
            r, ran = self.serve(require_peer=True)
        self.assertEqual((r["code"], ran), ("peer_refused", []))

    def test_the_real_start_requires_the_peer(self):
        text = read(os.path.join(os.path.dirname(__file__), "..", "rechner-agent-helper.py"))
        self.assertIn("Helper(agent_uid=parse_agent_uid(sys.argv[1:])), require_peer=True)", text)


if __name__ == "__main__":
    unittest.main()
