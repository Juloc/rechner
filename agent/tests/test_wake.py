"""Tests fuer die Netzwerkkarten in sysinfo (nics, agent 0.16.0) und das Aufwecken per Wake-on-LAN (Wort wake).
/sys ist ein Wegwerfordner, der Socket ist ersetzt: hier geht NIE ein echtes Paket ins Netz. Adressen aus den Dokumentationsbereichen
(192.0.2.0/24, MAC 00:00:5e:00:53:xx)."""
import os
import shutil
import tempfile
import unittest
from unittest import mock

from test_host import agent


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


if __name__ == "__main__":
    unittest.main()
