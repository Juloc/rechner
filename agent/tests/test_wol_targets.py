"""Own Wake-on-LAN targets an app sets (wol-targets.json), ported from JulOS tests/agent; the root-owned permission file always wins. No packet is sent: socket and networks are replaced."""
import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(__file__))
from test_roles import load  # noqa: E402

FILE = "# nas\nwol nas AA:BB:CC:DD:EE:FF 192.0.2.255\nwol pc 11:22:33:44:55:66\n"


class FakeSocket:
    sent = []

    def __init__(self, *a):
        self.opts = []

    def setsockopt(self, *a):
        self.opts.append(a)

    def bind(self, addr):
        pass

    def sendto(self, data, addr):
        FakeSocket.sent.append((data, addr, list(self.opts)))

    def close(self):
        pass


class Wol(unittest.TestCase):
    def setUp(self):
        self.a = load()
        FakeSocket.sent = []
        self.a.wol_networks = lambda *a, **k: []          # never the real network cards of this machine
        self.clock = [100.0]
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.a.STATE_DIR = self.tmp.name
        self.file = FILE

    def send(self, body, text=FILE, own=None):
        return self.a.wol_send(body, now=lambda: self.clock[0], sock_factory=FakeSocket, text=text, own={} if own is None else own)

    def api(self, method, name, body=None, text=None):
        return self.a.wol_targets_api(method, name, body, text=FILE if text is None else text)

    def own(self):
        return self.a.read_own_wol_targets()

    def test_refused_without_the_word(self):
        status, body = self.send({}, text="updates\nreboot\n")
        self.assertEqual((403, {"error": "not_permitted", "need": "wol"}), (status, body))
        self.assertEqual([], FakeSocket.sent)

    def test_unknown_target_is_refused_and_nothing_is_sent(self):
        status, body = self.send({"target": "other"})
        self.assertEqual((403, "unknown_target"), (status, body["error"]))
        self.assertEqual([], FakeSocket.sent)

    def test_caller_cannot_choose_mac_or_address(self):
        for body in ({"mac": "00:00:00:00:00:00"}, {"target": "nas", "broadcast": "192.0.2.4"}, [], {"target": 5}):
            self.assertEqual(400, self.send(body)[0])
        self.assertEqual([], FakeSocket.sent)

    def test_packet_bytes_and_destination(self):
        status, body = self.send({"target": "nas"})
        self.assertEqual((200, {"sent": True, "target": "nas", "mac": "aa:bb:cc:dd:ee:ff"}), (status, body))
        data, addr, opts = FakeSocket.sent[0]
        self.assertEqual(b"\xff" * 6 + bytes.fromhex("aabbccddeeff") * 16, data)
        self.assertEqual(102, len(data))
        self.assertEqual(("192.0.2.255", 9), addr)
        self.assertIn((self.a.socket.SOL_SOCKET, self.a.socket.SO_BROADCAST, 1), opts)

    def test_empty_body_uses_the_first_target_with_default_broadcast(self):
        self.assertEqual("nas", self.send({})[1]["target"])
        self.assertEqual("255.255.255.255", self.a.parse_wol_targets("wol pc 11:22:33:44:55:66")[0][2])

    def test_rate_limit_per_target(self):
        self.assertEqual(200, self.send({"target": "nas"})[0])
        self.clock[0] += 1
        self.assertEqual((429, "rate_limited"), (lambda r: (r[0], r[1]["error"]))(self.send({"target": "nas"})))
        self.assertEqual(200, self.send({"target": "pc"})[0])
        self.clock[0] += 5
        self.assertEqual(200, self.send({"target": "nas"})[0])

    def test_config_validation(self):
        bad = "wol a aa:bb:cc:dd:ee\nwol b aa:bb:cc:dd:ee:gg\nwol c aa-bb-cc-dd-ee-ff\nwol d aa:bb:cc:dd:ee:ff 999.1.1.1\nwol e aa:bb:cc:dd:ee:ff 10.0.0.255 extra\nwol A_ b\nwol\nwol f aa:bb:cc:dd:ee:ff:00\n"
        self.assertEqual([], self.a.parse_wol_targets(bad))
        many = "".join("wol t%d aa:bb:cc:dd:ee:0%d\n" % (i, i) for i in range(7))
        self.assertEqual(4, len(self.a.parse_wol_targets(many)))
        self.assertEqual([("nas", "aa:bb:cc:dd:ee:ff", "192.0.2.255"), ("pc", "11:22:33:44:55:66", "255.255.255.255")], self.a.parse_wol_targets(FILE))

    def test_word_comes_from_wol_lines(self):
        self.assertIn("wol", self.a.parse_permissions(FILE))
        self.assertIn("wol", self.a.parse_permissions("wol\nupdates"))
        self.assertNotIn("wol", self.a.parse_permissions("updates"))

    def test_route_is_reached_through_host_api(self):
        self.a.wol_send = lambda body: (200, {"routed": body})
        self.assertEqual((200, {"routed": {}}), self.a.host_api("POST", "/v1/host/wol", {}))

    # ---- 0.14.2: targets an app sets
    def test_set_replace_delete_list(self):
        r = self.api("PUT", "lab", {"mac": "AA-BB-CC-DD-EE-01", "broadcast": "192.0.2.255"}, text="")
        self.assertEqual((200, {"saved": True, "target": "lab", "mac": "aa:bb:cc:dd:ee:01"}), r)
        self.assertEqual({"lab": ("aa:bb:cc:dd:ee:01", "192.0.2.255")}, self.own())
        self.assertEqual(0o600, os.stat(os.path.join(self.tmp.name, "wol-targets.json")).st_mode & 0o777)
        self.assertEqual(200, self.api("PUT", "lab", {"mac": "aa:bb:cc:dd:ee:02"}, text="")[0])
        self.assertEqual({"lab": ("aa:bb:cc:dd:ee:02", "255.255.255.255")}, self.own())
        self.assertEqual((200, {"targets": [{"name": "lab", "mac": "aa:bb:cc:dd:ee:02", "broadcast": "255.255.255.255", "source": "app"}]}), self.api("GET", None, text=""))
        self.assertEqual((200, {"removed": True}), self.api("DELETE", "lab", text=""))
        self.assertEqual((200, {"removed": False}), self.api("DELETE", "lab", text=""))
        self.assertEqual({}, self.own())

    def test_list_marks_the_source(self):
        self.api("PUT", "lab", {"mac": "aa:bb:cc:dd:ee:01"})
        got = self.api("GET", None)[1]["targets"]
        self.assertEqual([("nas", "file"), ("pc", "file"), ("lab", "app")], [(t["name"], t["source"]) for t in got])

    def test_fixed_target_is_never_overwritten_or_deleted(self):
        for method, body in (("PUT", {"mac": "00:00:00:00:00:01"}), ("DELETE", None)):
            self.assertEqual((409, {"error": "fixed_target"}), self.api(method, "nas", body))
        self.assertEqual({}, self.own())

    def test_too_many_targets(self):
        for n in ("a", "b"):
            self.assertEqual(200, self.api("PUT", n, {"mac": "aa:bb:cc:dd:ee:01"})[0])
        self.assertEqual((409, {"error": "too_many_targets"}), self.api("PUT", "c", {"mac": "aa:bb:cc:dd:ee:01"}))
        self.assertEqual(200, self.api("PUT", "a", {"mac": "aa:bb:cc:dd:ee:09"})[0])      # replacing is not counted twice
        self.assertEqual(200, self.api("PUT", "c", {"mac": "aa:bb:cc:dd:ee:01"}, text="")[0])   # with an empty file there is room

    def test_public_broadcast_and_bad_input_are_refused(self):
        ok = {"mac": "aa:bb:cc:dd:ee:01"}
        for body in ({**ok, "broadcast": "8.8.8.8"}, {**ok, "broadcast": "1.2.3.255"}, {**ok, "broadcast": "example.com"}, {**ok, "broadcast": 5},
                     {**ok, "extra": 1}, {**ok, "target": "x"}, {}, {"mac": "aa:bb:cc:dd:ee"}, {"mac": "aa:bb:cc:dd:ee:gg"}, {"mac": "aa:bb-cc:dd-ee:ff"},
                     {"mac": "aabbccddeeff"}, {"mac": 5}, [], None):
            self.assertEqual((400, {"error": "invalid_request"}), self.api("PUT", "lab", body), body)
        for name in ("Lab", "-x", "a b", "x" * 33, ""):
            self.assertEqual(400, self.api("PUT", name, ok)[0], name)
        self.assertEqual({}, self.own())
        for bc in ("255.255.255.255", "10.0.0.255", "192.168.1.255", "172.16.0.255", "192.0.2.255"):
            self.assertEqual(200, self.api("PUT", "lab", {**ok, "broadcast": bc})[0], bc)

    def test_wol_send_works_with_only_an_own_target_and_no_word(self):
        status, body = self.send({}, text="updates\n", own={"lab": ("aa:bb:cc:dd:ee:01", "192.0.2.255")})
        self.assertEqual((200, {"sent": True, "target": "lab", "mac": "aa:bb:cc:dd:ee:01"}), (status, body))
        self.assertEqual(("192.0.2.255", 9), FakeSocket.sent[0][1])
        self.assertEqual(403, self.send({"target": "nas"}, text="updates\n", own={"lab": ("aa:bb:cc:dd:ee:01", "192.0.2.255")})[0])
        self.assertEqual(403, self.send({}, text="updates\n")[0])       # no word and no own target

    def test_file_target_wins_over_own_of_the_same_name(self):
        own = {"nas": ("00:00:00:00:00:01", "10.0.0.255"), "lab": ("aa:bb:cc:dd:ee:01", "255.255.255.255")}
        self.assertEqual("aa:bb:cc:dd:ee:ff", self.send({"target": "nas"}, own=own)[1]["mac"])
        self.assertEqual("lab", self.send({"target": "lab"}, own=own)[1]["target"])
        self.assertEqual([("nas", "file"), ("pc", "file"), ("lab", "app")], [(t[0], t[3]) for t in self.a.wol_all_targets(FILE, own)])

    def test_broken_file_counts_as_empty_with_one_warning(self):
        path = os.path.join(self.tmp.name, "wol-targets.json")
        for junk in ("{not json", "[]", "\"x\""):
            with open(path, "w") as f:
                f.write(junk)
            with self.assertLogs(self.a.log, "WARNING") as cm:
                self.assertEqual({}, self.own())
                self.assertEqual({}, self.own())
            self.assertEqual(1, len(cm.output))
            self.a._WOL_WARNED[0] = False
        with open(path, "w") as f:
            json.dump({"ok": {"mac": "aa:bb:cc:dd:ee:01"}, "bad": {"mac": "zz"}, "Bad": {"mac": "aa:bb:cc:dd:ee:01"}, "pub": {"mac": "aa:bb:cc:dd:ee:01", "broadcast": "8.8.8.8"}}, f)
        self.assertEqual(["ok"], list(self.own()))
        self.assertIn("wol", self.a.host_caps(exists=lambda p: False, which=lambda n: None))

    def test_requests_are_reached_through_host_api(self):
        self.a.wol_targets_api = lambda method, name, body, **kw: (200, {"routed": (method, name)})
        self.assertEqual((200, {"routed": ("PUT", "lab")}), self.a.host_api("PUT", "/v1/host/wol/targets/lab", {}))
        self.assertEqual((200, {"routed": ("DELETE", "lab")}), self.a.host_api("DELETE", "/v1/host/wol/targets/lab?x=1", None))
        self.assertEqual((200, {"routed": ("GET", None)}), self.a.host_api("GET", "/v1/host/wol/targets", None))
        self.a.ROLE = "desktop"
        self.assertEqual(403, self.a.agent_api("PUT", "/v1/host/wol/targets/lab", {})[0])

    def test_a_mac_of_an_own_target_counts_as_its_name_and_another_still_needs_both_words(self):
        own = {"lab": ("00:00:5e:00:53:01", "192.0.2.255")}
        self.assertEqual("lab", self.send({"mac": "00:00:5e:00:53:01"}, text="", own=own)[1]["target"])
        for text, need in (("", "wol-any"), ("wol-any\n", "wol"), ("wol\n", "wol-any")):
            self.assertEqual((403, {"error": "not_permitted", "need": need}), self.send({"mac": "00:00:5e:00:53:02"}, text=text, own=own), text)
        self.assertEqual(1, len(FakeSocket.sent))

    def test_new_names_do_not_get_around_the_rate_limit_and_the_table_does_not_grow(self):
        for i in range(20):
            got = self.send({}, text="", own={"t%d" % i: ("00:00:5e:00:53:01", "192.0.2.255")})
            self.assertEqual(200 if i < 4 else 429, got[0], i)
        self.assertEqual(4, len(FakeSocket.sent))
        self.assertEqual(4, len(self.a._WOL_LAST))
        self.assertEqual(200, self.send({"target": "nas"})[0])            # the file targets are not held up
        self.clock[0] += 5
        self.assertEqual(200, self.send({}, text="", own={"t9": ("00:00:5e:00:53:01", "192.0.2.255")})[0])
        self.assertEqual(["app:t9", "nas"], sorted(self.a._WOL_LAST))

    def test_an_app_target_with_a_public_broadcast_in_the_file_is_not_used(self):
        with open(os.path.join(self.tmp.name, "wol-targets.json"), "w") as f:
            json.dump({"pub": {"mac": "00:00:5e:00:53:01", "broadcast": "1.1.1.1"}}, f)
        self.assertEqual({}, self.own())
        status, body = self.a.wol_send({"target": "pub"}, sock_factory=FakeSocket, text="")
        self.assertEqual((403, "not_permitted"), (status, body["error"]))
        self.assertEqual([], FakeSocket.sent)

    def test_a_deeply_nested_file_counts_as_empty(self):
        with open(os.path.join(self.tmp.name, "wol-targets.json"), "w") as f:
            f.write("[" * 60000)
        self.assertEqual({}, self.own())


class LinkMethods(unittest.TestCase):
    """The server's request reaches the handler over the link: PUT and DELETE only for the wake targets (the 0.14.2 build first refused them with 400)."""

    def setUp(self):
        self.a = load()
        self.calls, self.replies = [], []
        link = self.a.Link({}, handler=lambda m, p, b: (self.calls.append((m, p, b)) or (200, {"ok": True})), progress=False)
        link.background = lambda id, fn: fn()
        link.reply = lambda id, status, body: self.replies.append((status, body))
        self.link = link

    def req(self, method, path, body=None):
        self.link.on_text({"t": "req", "id": 1, "method": method, "path": path, "body": body})
        return self.replies[-1][0]

    def test_put_and_delete_of_a_target_reach_the_handler(self):
        self.assertEqual(200, self.req("PUT", "/v1/host/wol/targets/nas", {"mac": "aa:bb:cc:dd:ee:ff"}))
        self.assertEqual(200, self.req("DELETE", "/v1/host/wol/targets/nas"))
        self.assertEqual(["PUT", "DELETE"], [c[0] for c in self.calls])

    def test_put_and_delete_elsewhere_are_still_refused(self):
        for method, path in (("PUT", "/v1/host/wol"), ("DELETE", "/v1/host/files/x"), ("PATCH", "/v1/host/wol/targets/nas"), ("PUT", "/v1/apps")):
            self.assertEqual(400, self.req(method, path))
        self.assertEqual([], self.calls)


if __name__ == "__main__":
    unittest.main()
