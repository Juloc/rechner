"""An update is installed only with a signature made at release time (the server holds no private key). Throwaway keys made here stand for the release key.
Also the workflow's own step (scripts/sign-agent-files.py signs a copy of the agent folder, the real agent code then installs from it) and the installer's check.
Run: python3 -I -m unittest discover -s agent/tests -t agent/tests"""
import atexit
import hashlib
import http.server
import importlib.util
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
FOLDER = os.path.join(REPO, "agent")
NAME = "rechner-agent"
SCRIPT_NAME = NAME + ".py"
CLIP_NAME = "rechner-clip.py"
SIGNER = os.path.join(REPO, "scripts", "sign-agent-files.py")


def load(folder=FOLDER):
    sys.dont_write_bytecode = True
    spec = importlib.util.spec_from_file_location("agent_under_signing_test", os.path.join(folder, SCRIPT_NAME))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def make_key(folder, name):
    path = os.path.join(folder, name)
    subprocess.run(["ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-C", "", "-f", path], check=True, stdin=subprocess.DEVNULL)
    with open(path + ".pub") as f:
        return path, " ".join(f.read().split()[:2])


def sign(data, key, namespace):
    with tempfile.TemporaryDirectory() as d:
        path = os.path.join(d, "f")
        with open(path, "wb") as f:
            f.write(data)
        subprocess.run(["ssh-keygen", "-q", "-Y", "sign", "-f", key, "-n", namespace, path], check=True, stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        with open(path + ".sig", "rb") as f:
            return f.read()


def trusted(agent_module):
    """For the other tests of the self-update: a throwaway release key that the loaded agent is told to know. Returns what signs a body as the release signs the agent."""
    folder = tempfile.mkdtemp()
    atexit.register(shutil.rmtree, folder, True)
    key, public = make_key(folder, "release")
    agent_module.UPDATE_KEYS = (public,)
    return lambda body: sign(body, key, "julos-agent-update:" + SCRIPT_NAME)


def new_agent(version="99.0.0", name=NAME, extra=""):
    return ('AGENT_VERSION = "%s"\nAGENT_NAME = "%s"      # of the test\n%s' % (version, name, extra)).encode()


class Origin:
    """A server that answers exactly the given paths and notes what was asked."""

    def __init__(self, test, files):
        self.requests = requests = []

        class H(http.server.BaseHTTPRequestHandler):
            def log_message(self, *a):
                pass

            def do_GET(self):
                requests.append(self.path)
                body = files.get(self.path)
                if body is None:
                    self.send_response(404)
                    self.end_headers()
                    return
                self.send_response(200)
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

        httpd = http.server.ThreadingHTTPServer(("127.0.0.1", 0), H)
        threading.Thread(target=httpd.serve_forever, args=(0.05,), daemon=True).start()
        test.addCleanup(httpd.server_close)
        test.addCleanup(httpd.shutdown)
        self.url = "http://127.0.0.1:%d" % httpd.server_address[1]


class Keys(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.keys = tempfile.mkdtemp()
        cls.addClassCleanup(shutil.rmtree, cls.keys, True)
        cls.release, cls.release_pub = make_key(cls.keys, "release")
        cls.other, cls.other_pub = make_key(cls.keys, "other")


class SignedUpdate(Keys):
    def setUp(self):
        self.agent = load()
        self.agent.UPDATE_KEYS = (self.release_pub,)
        self.dir = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.dir, True)
        self.script = os.path.join(self.dir, SCRIPT_NAME)
        self.old = new_agent("1.0.0")
        with open(self.script, "wb") as f:
            f.write(self.old)
        # the agent's temporary folders go here, so that a leftover is seen
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.addCleanup(setattr, tempfile, "tempdir", tempfile.tempdir)

    def signature(self, data, key=None, namespace=None):
        return sign(data, key or self.release, namespace or "julos-agent-update:" + SCRIPT_NAME)

    def serve(self, body, signature):
        files = {self.agent.UPDATE_PATH: body}
        if signature is not None:
            files[self.agent.UPDATE_PATH + ".sig"] = signature
        return Origin(self, files)

    def update(self, body, signature, version="99.0.0"):
        origin = self.serve(body, signature)
        message = {"path": self.agent.UPDATE_PATH, "sha256": hashlib.sha256(body).hexdigest(), "version": version}
        tempfile.tempdir = self.tmp
        try:
            return self.agent.apply_update(origin.url, message, script=self.script, allow_http=True, current="1.0.0"), origin
        finally:
            tempfile.tempdir = None

    def untouched(self):
        with open(self.script, "rb") as f:
            self.assertEqual(self.old, f.read())
        self.assertEqual([SCRIPT_NAME], os.listdir(self.dir), "no file is left beside the agent")
        self.assertEqual([], os.listdir(self.tmp), "no temporary folder is left")

    def refused(self, code, body, signature, version="99.0.0"):
        with self.assertRaises(self.agent.UpdateError) as e:
            self.update(body, signature, version)
        self.assertEqual(code, getattr(e.exception, "code", None), str(e.exception))
        self.untouched()

    def test_a_good_signature_replaces_the_agent_with_exactly_the_signed_bytes(self):
        body = new_agent()
        result, origin = self.update(body, self.signature(body))
        self.assertEqual(("99.0.0", True), result)
        with open(self.script, "rb") as f:
            self.assertEqual(body, f.read())
        self.assertEqual([self.agent.UPDATE_PATH, self.agent.UPDATE_PATH + ".sig"], origin.requests)
        self.assertEqual([SCRIPT_NAME], os.listdir(self.dir))
        self.assertEqual([], os.listdir(self.tmp))

    def test_a_second_key_in_the_list_counts_too(self):
        self.agent.UPDATE_KEYS = (self.release_pub, self.other_pub)
        body = new_agent()
        self.assertEqual(("99.0.0", True), self.update(body, self.signature(body, key=self.other))[0])

    def test_no_signature(self):
        self.refused("unsigned", new_agent(), None)

    def test_a_signature_of_another_key(self):
        body = new_agent()
        self.refused("bad_signature", body, self.signature(body, key=self.other))

    def test_one_changed_byte(self):
        body = new_agent(extra="x = 1\n")
        changed = body.replace(b"x = 1", b"x = 2")
        self.refused("bad_signature", changed, self.signature(body))

    def test_something_that_is_no_signature_or_a_huge_one(self):
        body = new_agent()
        self.refused("bad_signature", body, b"not a signature")
        self.refused("bad_signature", body, self.signature(body) + b"\n" * (17 * 1024))

    def test_another_namespace(self):
        body = new_agent()
        for namespace in ("file", "julos-agent-update", "julos-agent-update:other.py"):
            self.refused("bad_signature", body, self.signature(body, namespace=namespace))

    def test_another_file_with_its_own_good_signature(self):
        # the clip helper as it ships, signed as the release signs it: it must not pass as the agent
        with open(os.path.join(FOLDER, CLIP_NAME), "rb") as f:
            clip = f.read()
        self.refused("bad_signature", clip, self.signature(clip, namespace="julos-agent-update:" + CLIP_NAME))

    def test_a_signed_file_that_does_not_say_it_is_this_agent(self):
        for body in (new_agent(name="somebody-else"), b'AGENT_VERSION = "99.0.0"\n'):
            self.refused(None, body, self.signature(body))

    def test_a_signed_older_version_is_never_installed(self):
        older = new_agent("0.1.0")
        result, origin = self.update(older, self.signature(older), version="0.1.0")
        self.assertEqual(("1.0.0", False), result)
        self.assertEqual([], origin.requests)
        self.untouched()
        self.refused(None, older, self.signature(older), version="99.0.0")          # announced as newer: the file inside says otherwise

    def test_without_ssh_keygen(self):
        body = new_agent()
        self.agent.SSH_KEYGEN_PATHS = (os.path.join(self.tmp, "nothing", "ssh-keygen"),)
        self.refused("no_ssh_keygen", body, self.signature(body))

    def fake_keygen(self, text):
        folder = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, folder, True)
        path = os.path.join(folder, "ssh-keygen")
        with open(path, "w") as f:
            f.write("#!/bin/sh\n" + text + "\n")
        os.chmod(path, 0o755)
        self.agent.SSH_KEYGEN_PATHS = (path,)

    def test_a_ssh_keygen_that_is_too_old(self):
        body = new_agent()
        signature = self.signature(body)
        self.fake_keygen("echo 'ssh-keygen: unknown option -- Y' >&2; exit 1")
        self.refused("no_ssh_keygen", body, signature)

    def test_a_ssh_keygen_that_hangs(self):
        body = new_agent()
        signature = self.signature(body)
        self.fake_keygen("exec /bin/sleep 30")
        self.agent.VERIFY_TIMEOUT = 1
        start = time.monotonic()
        self.refused("verify_failed", body, signature)
        self.assertLess(time.monotonic() - start, 15)

    def test_ssh_keygen_is_named_by_its_full_path(self):
        self.assertEqual(("/usr/bin/ssh-keygen", "/usr/local/bin/ssh-keygen"), self.agent.SSH_KEYGEN_PATHS)

    def test_the_server_is_told_the_code(self):
        body = new_agent()
        origin = self.serve(body, None)
        self.agent.SCRIPT = self.script
        self.agent.AGENT_VERSION = "1.0.0"
        link = self.agent.Link({"server": origin.url, "token": "t", "allow_http": True}, transfers=False)
        replies = []
        link.reply = lambda id, status, answer: replies.append((status, answer))
        link.do_update(1, {"path": self.agent.UPDATE_PATH, "sha256": hashlib.sha256(body).hexdigest(), "version": "99.0.0"})
        self.assertEqual([(422, "unsigned")], [(s, a.get("code")) for s, a in replies])
        self.untouched()


class TheReleaseStep(Keys):
    """What the release workflow does, with a throwaway key: the copied agent knows that key instead of the real one, everything else is the shipped code."""

    def setUp(self):
        self.work = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.work, True)
        self.folder = os.path.join(self.work, "agent")
        shutil.copytree(FOLDER, self.folder, ignore=shutil.ignore_patterns("__pycache__", "tests", "*.sig", "*.md"))

    def know(self, pub):
        path = os.path.join(self.folder, SCRIPT_NAME)
        with open(path, encoding="utf-8") as f:
            text = f.read()
        text, n = re.subn(r'(?m)^UPDATE_KEYS = \(\n(    ".*",\n)+\)', 'UPDATE_KEYS = (\n    "%s",\n)' % pub, text)
        self.assertEqual(1, n)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)

    def sign_all(self):
        return subprocess.run([sys.executable, "-I", SIGNER, "--key", self.release, "--folder", self.folder], stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=120)

    def test_every_file_is_signed_and_the_real_agent_installs_from_it(self):
        self.know(self.release_pub)
        done = self.sign_all()
        self.assertEqual(0, done.returncode, done.stdout + done.stderr)
        names = sorted(n for n in os.listdir(self.folder) if n.endswith((".py", ".sh")))
        self.assertIn(CLIP_NAME, names)
        self.assertEqual(sorted(n + ".sig" for n in names), sorted(n for n in os.listdir(self.folder) if n.endswith(".sig")))
        agent = load(self.folder)
        with open(os.path.join(self.folder, SCRIPT_NAME), "rb") as f:
            shipped = f.read()
        with open(os.path.join(self.folder, SCRIPT_NAME + ".sig"), "rb") as f:
            signature = f.read()
        origin = Origin(self, {agent.UPDATE_PATH: shipped, agent.UPDATE_PATH + ".sig": signature})
        script = os.path.join(self.work, SCRIPT_NAME)
        with open(script, "wb") as f:
            f.write(new_agent("0.0.1"))
        message = {"path": agent.UPDATE_PATH, "sha256": hashlib.sha256(shipped).hexdigest(), "version": agent.AGENT_VERSION}
        self.assertEqual((agent.AGENT_VERSION, True), agent.apply_update(origin.url, message, script=script, allow_http=True, current="0.0.1"))

    def test_only_the_agent_says_it_is_the_agent(self):
        says = []
        for name in os.listdir(self.folder):
            with open(os.path.join(self.folder, name), "rb") as f:
                if re.search(rb'^AGENT_NAME\s*=', f.read(), re.M):
                    says.append(name)
        self.assertEqual([SCRIPT_NAME], says)

    def test_a_key_the_agents_do_not_know_fails_the_release_and_leaves_no_signature(self):
        self.know(self.other_pub)
        done = self.sign_all()
        self.assertNotEqual(0, done.returncode, done.stdout)
        self.assertEqual([], [n for n in os.listdir(self.folder) if n.endswith(".sig")])
        with open(self.release) as f:
            secret = f.read().splitlines()[1]
        self.assertNotIn(secret, done.stdout + done.stderr)

    def test_the_built_in_key_is_an_ed25519_key_and_the_installer_has_the_same(self):
        agent = load()
        self.assertTrue(agent.UPDATE_KEYS)
        for key in agent.UPDATE_KEYS:
            self.assertRegex(key, r"^ssh-ed25519 [A-Za-z0-9+/]{68}$")
        with open(os.path.join(FOLDER, "install-agent.sh"), encoding="utf-8") as f:
            listed = re.search(r'(?m)^UPDATE_KEYS="([^"]+)"', f.read()).group(1)
        self.assertEqual(list(agent.UPDATE_KEYS), listed.split("\n"))


class InstallerCheck(Keys):
    """The check_signature function of install-agent.sh, run by sh with a stand-in for the download."""

    def run_check(self, name="file.py", signed_as=None, key=None, served=True, keygen=None, content=b"print(1)\n"):
        work = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, work, True)
        with open(os.path.join(FOLDER, "install-agent.sh"), encoding="utf-8") as f:
            found = re.search(r"(?ms)^# >>> signature check\n(.*?)^# <<< signature check\n", f.read())
        self.assertIsNotNone(found, "install-agent.sh has no signature check")
        block = found.group(1)
        block, n = re.subn(r'(?m)^UPDATE_KEYS="[^"]+"', 'UPDATE_KEYS="%s"' % self.release_pub, block)
        self.assertEqual(1, n)
        if keygen is not None:
            block = re.sub(r"(?m)^SIGNATURE_KEYGEN=.*$", 'SIGNATURE_KEYGEN="%s"' % keygen, block)
        download, server = os.path.join(work, "download"), os.path.join(work, "server")
        os.makedirs(download)
        os.makedirs(server)
        with open(os.path.join(download, name), "wb") as f:
            f.write(content)
        if served:
            with open(os.path.join(server, name + ".sig"), "wb") as f:
                f.write(sign(b"print(1)\n", key or self.release, "julos-agent-update:" + (signed_as or name)))
        harness = ('set -eu\nSERVER=https://os.example.org\nsay() { printf "%%s\\n" "$*"; }\nwarn() { printf "warning: %%s\\n" "$*"; }\ndie() { printf "error: %%s\\n" "$*"; exit 1; }\n'
                   'have() { command -v "$1" >/dev/null 2>&1; }\nfetch() { cp "%s/${1##*/}" "$2"; }\n%s\ncheck_signature %s "%s"\nsay went-on\n') % (server, block, name, download)
        done = subprocess.run(["sh", "-c", harness], capture_output=True, text=True, timeout=60)
        return done.returncode, done.stdout + done.stderr

    def test_a_good_signature(self):
        code, said = self.run_check()
        self.assertEqual(0, code, said)
        self.assertIn("signature ok: file.py", said)

    def test_a_wrong_signature_stops_the_installer(self):
        for case in ({"key": self.other}, {"signed_as": "other.py"}, {"content": b"print(2)\n"}):
            code, said = self.run_check(**case)
            self.assertEqual(1, code, said)
            self.assertNotIn("went-on", said)
            self.assertIn("does not fit", said)

    def test_without_a_signature_or_ssh_keygen_it_says_so_and_goes_on(self):
        for case, words in (({"served": False}, "no signature"), ({"keygen": "/nothing/ssh-keygen"}, "no ssh-keygen")):
            code, said = self.run_check(**case)
            self.assertEqual(0, code, said)
            self.assertIn("warning:", said)
            self.assertIn(words, said)
            self.assertIn("went-on", said)

    def test_the_installer_checks_every_download(self):
        with open(os.path.join(FOLDER, "install-agent.sh"), encoding="utf-8") as f:
            text = f.read()
        fetched = re.search(r"(?ms)^fetch_checked\(\) \{\n(.*?)^\}", text).group(1)
        self.assertIn('check_signature "$name" "$dest"', fetched)


if __name__ == "__main__":
    unittest.main()
