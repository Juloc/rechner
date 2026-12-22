"""Tests fuer die Netzwerkkarten in sysinfo (nics, agent 0.16.0) und das Aufwecken per Wake-on-LAN (POST /v1/host/wol, Woerter wol und wol-any; Form wie JulOS 0.14.1 plus {"mac"}).
/sys ist ein Wegwerfordner, der Socket ist ersetzt: hier geht NIE ein echtes Paket ins Netz. Adressen aus den Dokumentationsbereichen
(192.0.2.0/24, MAC 00:00:5e:00:53:xx)."""
import os
import shutil
import socket
import subprocess
import tempfile
import unittest
from unittest import mock

from test_host import agent

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))


def fake_sys(root, nics):
    """nics: {name: {"mac": "..", "state": "up", "device": True, "bridge": False, "wakeup": "enabled"|None}}"""
    for name, n in nics.items():
        d = os.path.join(root, "class", "net", name)
        os.makedirs(d, exist_ok=True)
        with open(os.path.join(d, "address"), "w") as f:
            f.write(n.get("mac", "00:00:5e:00:53:01") + "\n")
        with open(os.path.join(d, "operstate"), "w") as f:
            f.write(n.get("state", "up") + "\n")
        if n.get("device", True):
            os.makedirs(os.path.join(d, "device", "power"), exist_ok=True)
            if n.get("wakeup"):
                with open(os.path.join(d, "device", "power", "wakeup"), "w") as f:
                    f.write(n["wakeup"] + "\n")
        if n.get("bridge"):
            os.makedirs(os.path.join(d, "bridge"), exist_ok=True)


def addr(iface, address, prefix=24):
    return {"iface": iface, "family": 4, "address": address, "prefix": prefix}


class NicTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def test_only_real_cards_are_listed(self):
        fake_sys(self.tmp, {
            "lo": {"mac": "00:00:00:00:00:00", "state": "unknown", "device": False},
            "eno1": {"mac": "00:00:5E:00:53:0A", "wakeup": "enabled"},
            "wlp2s0": {"mac": "00:00:5e:00:53:0b", "state": "down", "wakeup": "disabled"},
            "enp3s0": {"mac": "00:00:5e:00:53:0c"},                                   # wakeup nicht lesbar: kein wol
            "br0": {"mac": "00:00:5e:00:53:0d", "bridge": True},
            "docker0": {"mac": "00:00:5e:00:53:0e"},
            "br-1a2b3c": {"mac": "00:00:5e:00:53:0f"},
            "veth12ab": {"mac": "00:00:5e:00:53:10"},
            "tun0": {"mac": "00:00:5e:00:53:11"},
            "virbr0": {"mac": "00:00:5e:00:53:12"},
            "wg0": {"mac": "00:00:5e:00:53:13", "device": False},
            "vlan5": {"mac": "00:00:5e:00:53:14", "device": False},                   # virtuell: kein device
            "eth9": {"mac": "00:00:00:00:00:00"},                                     # keine brauchbare Adresse
            "eth8": {"mac": "nonsense"},
        })
        got = agent.read_nics(self.tmp, [addr("eno1", "192.0.2.10"), addr("eno1", "198.51.100.7", 25), {"iface": "eno1", "family": 6, "address": "2001:db8::10", "prefix": 64},
                                         addr("wlp2s0", "192.0.2.30", 24), addr("docker0", "172.17.0.1", 16)])
        self.assertEqual(got, [
            {"name": "eno1", "mac": "00:00:5e:00:53:0a", "up": True, "ipv4": ["192.0.2.10/24", "198.51.100.7/25"], "wol": True},
            {"name": "enp3s0", "mac": "00:00:5e:00:53:0c", "up": True, "ipv4": []},
            {"name": "wlp2s0", "mac": "00:00:5e:00:53:0b", "up": False, "ipv4": ["192.0.2.30/24"], "wol": False},
        ])

    def test_no_sys_or_no_address_list_is_not_an_error(self):
        self.assertEqual(agent.read_nics(os.path.join(self.tmp, "missing")), [])
        fake_sys(self.tmp, {"eno1": {"mac": "00:00:5e:00:53:0a"}})
        self.assertEqual(agent.read_nics(self.tmp), [{"name": "eno1", "mac": "00:00:5e:00:53:0a", "up": True, "ipv4": []}])

    def test_sysinfo_carries_nics(self):
        fake_sys(self.tmp, {"eno1": {"mac": "00:00:5e:00:53:0a"}})
        proc, etc, run = (os.path.join(self.tmp, n) for n in ("proc", "etc", "run"))
        for d in (proc, etc, run):
            os.makedirs(d)
        with mock.patch.object(agent, "run_cmd", lambda *a, **k: None), mock.patch.object(agent, "health_snapshot", lambda: {}):
            info = agent.collect_sysinfo(proc, etc, run, sysfs=self.tmp)
        self.assertEqual([n["name"] for n in info["nics"]], ["eno1"])


class FakeSocket:
    """Merkt, was gesendet wird; ein echtes Paket geht nie hinaus."""
    made = []

    def __init__(self, *a):
        self.args, self.opts, self.bound, self.sent, self.closed = a, [], None, [], False
        FakeSocket.made.append(self)

    def setsockopt(self, *a):
        self.opts.append(a)

    def bind(self, addr):
        self.bound = addr

    def sendto(self, data, addr):
        self.sent.append((data, addr))

    def close(self):
        self.closed = True


def sent_of():
    return [(s.bound, a) for s in FakeSocket.made for _, a in s.sent]


MAC = "00:00:5e:00:53:2a"
MAC_BYTES = bytes([0x00, 0x00, 0x5e, 0x00, 0x53, 0x2a])
FILE = "# nas\nwol nas 00:00:5E:00:53:20 192.0.2.255\nwol pc 00:00:5e:00:53:21\n"
ADDRESSES = [addr("eno1", "192.0.2.10", 24), addr("wlp2s0", "198.51.100.77", 25), addr("eno2", "203.0.113.5", 24), addr("eno1", "192.0.2.99", 31), addr("docker0", "172.17.0.1", 16)]


class WolBase(unittest.TestCase):
    def setUp(self):
        self.sys = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.sys, True)
        fake_sys(self.sys, {"eno1": {"mac": "00:00:5e:00:53:0a"}, "wlp2s0": {"mac": "00:00:5e:00:53:0b"}, "eno2": {"mac": "00:00:5e:00:53:0c", "state": "down"},
                            "docker0": {"mac": "00:00:5e:00:53:0d"}})
        FakeSocket.made = []
        agent._WOL_LAST.clear()
        self.clock = [100.0]
        for m in (mock.patch.object(agent, "SYSFS", self.sys), mock.patch.object(agent, "read_addresses", lambda proc="/proc": list(ADDRESSES))):
            m.start()
            self.addCleanup(m.stop)

    def send(self, body, text=FILE, factory=FakeSocket):
        return agent.wol_send(body, now=lambda: self.clock[0], sock_factory=factory, text=text)


class MagicPacketTests(unittest.TestCase):
    def test_the_packet_is_six_ff_and_sixteen_times_the_address(self):
        packet = agent.wol_packet(MAC)
        self.assertEqual(len(packet), 102)
        self.assertEqual(packet[:6], b"\xff" * 6)
        self.assertEqual(packet[6:], MAC_BYTES * 16)
        self.assertEqual(packet, bytes.fromhex("ffffffffffff" + "00005e00532a" * 16))

    def test_the_address_must_be_six_hex_pairs_and_a_real_target(self):
        self.assertEqual(agent.wol_mac(MAC), MAC)
        self.assertEqual(agent.wol_mac(MAC.upper()), MAC)
        for bad in (None, 5, [], MAC.replace(":", "-"), MAC.replace(":", ""), MAC + ":00", MAC[:-3], " " + MAC, MAC + "\n", "00:00:5e:00:53:zz", "00:00:5e:00:53:2", "000:00:5e:00:53:2a",
                    "00:00:00:00:00:00", "ff:ff:ff:ff:ff:ff", "FF:FF:FF:FF:FF:FF", "01:00:5e:00:00:01", "33:33:00:00:00:01", ""):
            self.assertIsNone(agent.wol_mac(bad), repr(bad))


class WolTargetTests(WolBase):
    """Die Form von JulOS 0.14.1: Ziele nur aus der Rechte-Datei, der Aufrufer waehlt einen Namen."""

    def test_refused_without_the_word(self):
        for text in ("updates\nreboot\n", "wol-any\n", ""):
            self.assertEqual(self.send({}, text=text), (403, {"error": "not_permitted", "need": "wol"}))
        self.assertEqual(FakeSocket.made, [])

    def test_unknown_target_is_refused_and_nothing_is_sent(self):
        status, body = self.send({"target": "other"})
        self.assertEqual((403, "unknown_target"), (status, body["error"]))
        self.assertEqual((403, "unknown_target"), (lambda r: (r[0], r[1]["error"]))(self.send({}, text="wol\n")))        # das Wort allein: kein Ziel
        self.assertEqual(FakeSocket.made, [])

    def test_the_caller_cannot_give_an_address_or_a_wrong_shape(self):
        for body in ({"target": "nas", "broadcast": "1.2.3.4"}, {"broadcast": "192.0.2.255", "mac": MAC}, {"target": "nas", "mac": MAC}, [], None, "nas", {"target": 5}, {"mac": 5}, {"x": 1}):
            self.assertEqual(self.send(body)[0:2][0], 400, repr(body))
            self.assertEqual(self.send(body)[1], {"error": "invalid_request"}, repr(body))
        self.assertEqual(FakeSocket.made, [])

    def test_packet_bytes_and_destination(self):
        status, body = self.send({"target": "nas"})
        self.assertEqual((200, {"sent": True, "target": "nas", "mac": "00:00:5e:00:53:20"}), (status, body))
        (s,) = FakeSocket.made
        self.assertEqual(s.args, (socket.AF_INET, socket.SOCK_DGRAM))
        self.assertEqual(s.sent, [(bytes.fromhex("ffffffffffff" + "00005e005320" * 16), ("192.0.2.255", 9))])
        self.assertEqual(len(s.sent[0][0]), 102)
        self.assertIn((socket.SOL_SOCKET, socket.SO_BROADCAST, 1), s.opts)
        self.assertTrue(s.closed)

    def test_empty_body_uses_the_first_target_with_the_default_broadcast(self):
        self.assertEqual("nas", self.send({})[1]["target"])
        self.assertEqual("255.255.255.255", agent.parse_wol_targets("wol pc 00:00:5e:00:53:21")[0][2])
        self.send({"target": "pc"})
        self.assertEqual(sent_of()[-4], (("192.0.2.10", 0), ("192.0.2.255", 9)))          # ohne eigene Broadcast-Adresse je eigenem Netz (C5), nicht ueber einen ungebundenen Socket

    def test_rate_limit_per_target(self):
        self.assertEqual(200, self.send({"target": "nas"})[0])
        self.clock[0] += 1
        self.assertEqual((429, "rate_limited"), (lambda r: (r[0], r[1]["error"]))(self.send({"target": "nas"})))
        self.assertEqual(200, self.send({"target": "pc"})[0])
        self.clock[0] += 5
        self.assertEqual(200, self.send({"target": "nas"})[0])

    def test_a_failing_send_is_500(self):
        class Failing(FakeSocket):
            def sendto(self, data, addr):
                raise OSError("Network is unreachable")
        self.assertEqual(self.send({"target": "nas"}, factory=Failing), (500, {"error": "failed"}))
        self.assertEqual(self.send({"target": "nas"})[0], 200)                                   # ein Fehlschlag zaehlt nicht fuer die Wartezeit

    def test_config_validation(self):
        bad = ("wol a 00:00:5e:00:53\nwol b 00:00:5e:00:53:zz\nwol c 00-00-5e-00-53-2a\nwol d 00:00:5e:00:53:2a 999.1.1.1\nwol e 00:00:5e:00:53:2a 192.0.2.255 extra\nwol A_ b\nwol\n"
               "wol f 00:00:5e:00:53:2a:00\n")
        self.assertEqual([], agent.parse_wol_targets(bad))
        many = "".join("wol t%d 00:00:5e:00:53:0%d\n" % (i, i) for i in range(7))
        self.assertEqual(4, len(agent.parse_wol_targets(many)))
        self.assertEqual([("nas", "00:00:5e:00:53:20", "192.0.2.255"), ("pc", "00:00:5e:00:53:21", "255.255.255.255")], agent.parse_wol_targets(FILE))

    def test_the_word_comes_from_wol_lines_and_wol_any_is_its_own_word(self):
        self.assertIn("wol", agent.parse_permissions(FILE))
        self.assertIn("wol", agent.parse_permissions("wol\nupdates"))
        self.assertIn("wol", agent.parse_permissions("wol\tpc 00:00:5e:00:53:21"))
        self.assertNotIn("wol", agent.parse_permissions("updates\nwol-any\nwolf\nwake"))
        self.assertEqual(agent.parse_permissions("wol-any\nWOL-ANY # x\nwol-any extra\n"), {"wol-any"})
        self.assertIn("wol", agent.CONTROL_RIGHTS)
        self.assertIn("wol-any", agent.CONTROL_RIGHTS)

    def test_the_route_is_reached_through_host_api_and_takes_only_post(self):
        with mock.patch.object(agent, "wol_send", lambda body: (200, {"routed": body})):
            self.assertEqual((200, {"routed": {"target": "x"}}), agent.host_api("POST", "/v1/host/wol", {"target": "x"}))
        self.assertEqual(agent.host_api("GET", "/v1/host/wol", None)[0], 404)

    def test_the_word_adds_the_capability_to_the_hello(self):
        with mock.patch.object(agent, "permissions", lambda args=None: {"wol"}):
            self.assertIn("wol", agent.host_caps())
        with mock.patch.object(agent, "permissions", lambda args=None: {"wol-any"}):
            self.assertNotIn("wol", agent.host_caps())


class WolMacTests(WolBase):
    """Die Erweiterung: {"mac"} (strenge Pruefung); ein Ziel der Datei wie sein Name, jede andere MAC nur mit wol-any und nur in die eigenen Netze."""
    ANY = FILE + "wol-any\n"

    def test_a_mac_of_a_target_works_like_its_name(self):
        status, body = self.send({"mac": "00:00:5E:00:53:20"})                     # ohne wol-any, gross geschrieben
        self.assertEqual((200, {"sent": True, "target": "nas", "mac": "00:00:5e:00:53:20"}), (status, body))
        (s,) = FakeSocket.made
        self.assertEqual(s.sent, [(agent.wol_packet("00:00:5e:00:53:20"), ("192.0.2.255", 9))])         # der Broadcast aus der Datei
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:20"})[0], 429)           # die Wartezeit gilt fuer das Ziel, ob mit Name oder MAC

    def test_any_other_mac_needs_wol_any(self):
        self.assertEqual(self.send({"mac": MAC}), (403, {"error": "not_permitted", "need": "wol-any"}))
        self.assertEqual(FakeSocket.made, [])

    def test_with_wol_any_the_packet_goes_only_to_the_own_networks(self):
        status, body = self.send({"mac": MAC.upper()}, text=self.ANY)
        self.assertEqual((status, body["sent"], body["target"], body["mac"]), (200, True, None, MAC))
        self.assertEqual(body["to"], [{"iface": "eno1", "to": "192.0.2.255"}, {"iface": "eno1", "to": "255.255.255.255"},
                                      {"iface": "wlp2s0", "to": "198.51.100.127"}, {"iface": "wlp2s0", "to": "255.255.255.255"}])       # eno2 unten, docker0 virtuell, /31 ohne Broadcast
        self.assertEqual(sent_of(), [(("192.0.2.10", 0), ("192.0.2.255", 9)), (("192.0.2.10", 0), ("255.255.255.255", 9)),
                                     (("198.51.100.77", 0), ("198.51.100.127", 9)), (("198.51.100.77", 0), ("255.255.255.255", 9))])
        allowed = {"192.0.2.255", "198.51.100.127", "255.255.255.255"}
        for s in FakeSocket.made:
            self.assertTrue(s.closed)
            self.assertIn((socket.SOL_SOCKET, socket.SO_BROADCAST, 1), s.opts)
            self.assertTrue(all(d == agent.wol_packet(MAC) and a[0] in allowed and a[1] == 9 for d, a in s.sent))

    def test_the_caller_never_names_an_address_even_with_wol_any(self):
        for n, bad in enumerate(("192.0.2.255", "8.8.8.8", "255.255.255.255", "", None, 5)):
            self.assertEqual(self.send({"mac": MAC, "broadcast": bad}, text=self.ANY), (400, {"error": "invalid_request"}), repr(bad))
        self.assertEqual(FakeSocket.made, [])

    def test_a_bad_mac_is_400_and_sends_nothing(self):
        for bad in ("", "ff:ff:ff:ff:ff:ff", "00:00:00:00:00:00", "00-00-5e-00-53-2a", "00:00:5e:00:53", "01:00:5e:00:00:01", "00:00:5e:00:53:2a\n"):
            self.assertEqual(self.send({"mac": bad}, text=self.ANY), (400, {"error": "bad_mac"}), repr(bad))
        self.assertEqual(FakeSocket.made, [])

    def test_without_the_word_wol_the_mac_form_is_403_too(self):
        self.assertEqual(self.send({"mac": MAC}, text="wol-any\n"), (403, {"error": "not_permitted", "need": "wol"}))

    def test_without_a_network_card_the_limited_broadcast_is_tried_once(self):
        with mock.patch.object(agent, "read_addresses", lambda proc="/proc": []):
            status, body = self.send({"mac": MAC}, text=self.ANY)
        self.assertEqual((status, body["to"]), (200, [{"iface": "", "to": "255.255.255.255"}]))

    def test_rate_limit_and_failure_for_the_any_form(self):
        self.assertEqual(self.send({"mac": MAC}, text=self.ANY)[0], 200)
        self.assertEqual(self.send({"mac": MAC}, text=self.ANY)[0], 429)
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:2b"}, text=self.ANY)[0], 429)            # alle MACs ausserhalb der Datei teilen eine Wartezeit (C2)
        self.clock[0] += 5

        class Failing(FakeSocket):
            def sendto(self, data, addr):
                raise OSError("Network is unreachable")
        self.assertEqual(self.send({"mac": "00:00:5e:00:53:2c"}, text=self.ANY, factory=Failing), (500, {"error": "failed"}))


class InstallerWolTests(unittest.TestCase):
    def dry(self, *extra):
        script = os.path.join(ROOT, "install-agent.sh")
        env = dict(os.environ, RECHNER_INSTALL_FAKE_DESKTOP="0", RECHNER_INSTALL_FAKE_HOME="/nonexistent/home")
        p = subprocess.run(["sh", script, "--dry-run", "--host", "--server", "https://julos.example.org", "--code", "ABCDE-FGHIJ", *extra], capture_output=True, text=True, timeout=60, env=env)
        return p.returncode, p.stdout, p.stderr

    def test_the_installer_knows_the_words_and_never_sets_them_by_default(self):
        for word in ("wol", "wol-any"):
            rc, out, err = self.dry("--allow", word)
            self.assertEqual(rc, 0, err)
            self.assertIn("add the words: " + word, out)
            self.assertNotIn("rechner-agent-helper.py", out)                  # die Woerter brauchen den root-Helfer nicht
        rc, out, err = self.dry()
        self.assertEqual(rc, 0, err)
        self.assertNotIn("add the words", out)                                # ohne --allow nie ein Wort
        rc, out, _ = self.dry("--help")
        self.assertIn("wol-any", out)
        rc, out, err = self.dry("--allow", "wake")
        self.assertNotEqual(rc, 0)

    def test_an_old_file_gives_only_the_first_word_of_a_line(self):
        sh = os.path.join(ROOT, "install-agent.sh")
        with open(sh) as fh:
            text = fh.read()
        line = [l for l in text.splitlines() if "for w in $(sed -e 's/#.*//'" in l]
        self.assertEqual(len(line), 1)
        d = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, d, True)
        f = os.path.join(d, "permissions")
        with open(f, "w") as fh:
            fh.write("# c\nwol updates 00:00:5e:00:53:21 192.0.2.255\n\twol-any  # x\nlogs\r\nwol\tpc 00:00:5e:00:53:22\n")
        cmd = line[0].strip().split(";")[0].replace('"$f"', '"%s"' % f)
        out = subprocess.run(["sh", "-c", cmd.replace("for w in ", "for w in ", 1) + "; do echo \"$w\"; done"], capture_output=True, text=True).stdout.split()
        self.assertEqual(out, ["wol", "wol-any", "logs", "wol"])


if __name__ == "__main__":
    unittest.main()
