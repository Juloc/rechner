"""The installer run for real, but inside a throwaway folder: every system path of the script is rewritten into it, and systemctl, useradd, runuser, chown, curl, getent, id and
python3 (for the agent itself) are stand-ins on PATH. Nothing of this machine is read or changed. It checks the order of a move: nothing old is stopped or removed before the new
agent is enrolled and runs, and exactly one agent answers the host requests."""
import os
import pwd
import re
import shutil
import subprocess
import sys
import tempfile
import unittest

AGENT_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
ME = pwd.getpwuid(os.getuid()).pw_name
SERVER = "https://os.example.org"
CODE = "ABCDE-FGHIJ"

STUBS = {
    "id": r'''#!/bin/sh
if [ "$*" = "-u" ]; then echo "${FAKE_UID:-0}"; exit 0; fi
for a in "$@"; do last=$a; done
if [ "$last" = rechner-agent ]; then
  [ -f "$SANDBOX/state/user-rechner-agent" ] || exit 1
  exec /usr/bin/id -u
fi
exec /usr/bin/id "$@"
''',
    "stat": r'''#!/bin/sh
if [ "$1" = -c ] && [ "$2" = %u ]; then echo 0; else exec /usr/bin/stat "$@"; fi
''',
    "useradd": '#!/bin/sh\n: > "$SANDBOX/state/user-rechner-agent"; mkdir -p "$SANDBOX/var/lib/rechner-agent"\n',
    "userdel": '#!/bin/sh\nrm -f "$SANDBOX/state/user-rechner-agent"\n',
    "runuser": '#!/bin/sh\nshift 3\nexec "$@"\n',
    "chown": "#!/bin/sh\nexit 0\n",
    "sleep": "#!/bin/sh\nexit 0\n",
    "ps": "#!/bin/sh\nexit 0\n",
    "loginctl": "#!/bin/sh\nexit 0\n",
    "getent": r'''#!/bin/sh
[ "$1" = passwd ] && printf '%s:x:1:1::%s:/bin/sh\n' "$2" "$SANDBOX/home/$2"
exit 0
''',
    "systemctl": r'''#!/bin/sh
echo "$*" >> "$SANDBOX/state/systemctl.log"
[ "$1" != --user ] || exit 0
cmd=$1; shift
for a in "$@"; do unit=$a; done
case "$cmd" in
  enable) : > "$SANDBOX/state/enabled/$unit"; case "$*" in *--now*) : > "$SANDBOX/state/active/$unit" ;; esac ;;
  disable) rm -f "$SANDBOX/state/enabled/$unit"; case "$*" in *--now*) rm -f "$SANDBOX/state/active/$unit" ;; esac ;;
  restart|start)
    if [ "$unit" = rechner-agent.service ]; then
      rm -f "$SANDBOX/state/active/$unit"
      [ -z "${FAIL_START:-}" ] && [ -f "$SANDBOX/var/lib/rechner-agent/.config/rechner/agent.json" ] || exit 1
    fi
    : > "$SANDBOX/state/active/$unit" ;;
  is-active) [ -f "$SANDBOX/state/active/$unit" ] || exit 3 ;;
esac
exit 0
''',
    "curl": r'''#!/bin/sh
dest="" url=""
while [ $# -gt 0 ]; do
  case "$1" in -o) dest=$2; shift ;; http*) url=$1 ;; esac
  shift
done
name=${url##*/}
[ "$name" != "${FAIL_DOWNLOAD:-}" ] || exit 22
if [ "$name" = SHA256SUMS ]; then
  cd "$AGENT_SOURCE" && sha256sum rechner-agent.py rechner-clip.py rechner-agent-helper.py > "$dest"
else
  cp "$AGENT_SOURCE/$name" "$dest"
fi
''',
    "python3": r'''#!/bin/sh
for a in "$@"; do
  case "$a" in
    */rechner-agent.py|*/julos-agent.py|*/rechner-clip.py)
      case " $* " in
        *" --code-stdin "*)
          read -r code
          [ -z "${FAIL_ENROL:-}" ] || exit 1
          mkdir -p "$HOME/.config/rechner" && echo '{"token":"new"}' > "$HOME/.config/rechner/agent.json" ;;
      esac
      exit 0 ;;
  esac
done
exec "$REAL_PYTHON" "$@"
''',
}


class Machine:
    """A made-up machine in a temporary folder."""

    def __init__(self, test):
        self.root = os.path.realpath(tempfile.mkdtemp())
        test.addCleanup(shutil.rmtree, self.root, True)
        for d in ("bin", "state/active", "state/enabled", "etc/systemd/system", "opt", "var/lib", "run/systemd/system", "tmp", "home/" + ME, "usr/local/libexec"):
            os.makedirs(self.p(d), exist_ok=True)
        for name, text in STUBS.items():
            self.put("bin/" + name, text, 0o755)
        with open(os.path.join(AGENT_DIR, "install-agent.sh"), encoding="utf-8") as f:
            script = f.read()
        for old, new in (("/etc/", self.root + "/etc/"), ("/opt/", self.root + "/opt/"), ("/usr/local/libexec/", self.root + "/usr/local/libexec/"),
                         ("VARLIB=/var/lib", "VARLIB=" + self.root + "/var/lib"), ("/run/systemd/system", self.root + "/run/systemd/system"),
                         ("warn_single_agents /home", "warn_single_agents " + self.root + "/home")):
            script = script.replace(old, new)
        assert not re.search(r"(?m)^\s*[A-Z_]+=/(etc|opt|var|usr/local)", script), "a system path was not rewritten"
        self.put("install-agent.sh", script)

    def p(self, rel):
        return os.path.join(self.root, rel)

    def put(self, rel, text="", mode=0o644):
        os.makedirs(os.path.dirname(self.p(rel)), exist_ok=True)
        with open(self.p(rel), "w") as f:
            f.write(text)
        os.chmod(self.p(rel), mode)

    def read(self, rel):
        with open(self.p(rel)) as f:
            return f.read()

    def has(self, rel):
        return os.path.exists(self.p(rel))

    def run(self, *args, desktop=False, **env):
        e = {"PATH": self.p("bin") + ":/usr/bin:/bin", "SANDBOX": self.root, "TMPDIR": self.p("tmp"), "AGENT_SOURCE": AGENT_DIR, "REAL_PYTHON": sys.executable,
             "SUDO_USER": ME, "RECHNER_INSTALL_FAKE_DESKTOP": "1" if desktop else "0", "HOME": self.p("home/" + ME), **env}
        p = subprocess.run(["sh", self.p("install-agent.sh"), "--server", SERVER, *args], capture_output=True, text=True, env=e, cwd=self.root, timeout=120)
        return p.returncode, p.stdout + p.stderr

    # ---- what was there before
    def helper(self, name, user):
        self.put("etc/systemd/system/%s-helper.socket" % name, "[Socket]\nSocketUser=%s\n" % user)
        self.put("etc/systemd/system/%s-helper@.service" % name, "[Service]\n")
        self.put("usr/local/libexec/%s/%s-helper.py" % (name, name), "old\n")
        self.put("state/active/%s-helper.socket" % name)

    def old_service(self, token=True):
        self.put("etc/systemd/system/julos-agent.service", "[Service]\nUser=%s\nSupplementaryGroups=docker\n" % ME)
        self.put("state/active/julos-agent.service")
        self.put("state/enabled/julos-agent.service")
        self.put("etc/julos-agent/permissions", "updates\nwol nas 00:00:5e:00:53:01 192.0.2.255\n")
        os.chmod(self.p("etc/julos-agent"), 0o755)
        if token:
            self.put("var/lib/julos-agent/.config/julos/agent.json", '{"token":"old"}\n', 0o600)
        os.makedirs(self.p("opt/julos-agent"))
        self.helper("julos-agent", "root")

    def single_agent(self, name="rechner-agent", short="rechner", words="updates\n"):
        app = "home/%s/.local/share/%s" % (ME, short)
        self.put(app + "/%s.py" % name, "old\n")
        self.entry = "home/%s/.config/autostart/%s.desktop" % (ME, name)
        self.put(self.entry, '[Desktop Entry]\nExec=/usr/bin/python3 "%s/%s.py" --desktop\n' % (self.p(app), name))
        self.put("home/%s/.config/%s/agent.json" % (ME, short), '{"token":"old"}\n', 0o600)
        self.put("etc/%s/permissions" % name, words)
        os.chmod(self.p("etc/" + name), 0o755)
        self.helper(name, ME)

    def old_service_runs(self, t):
        for rel in ("etc/systemd/system/julos-agent.service", "state/active/julos-agent.service", "state/enabled/julos-agent.service",
                    "etc/systemd/system/julos-agent-helper.socket", "usr/local/libexec/julos-agent/julos-agent-helper.py"):
            t.assertTrue(self.has(rel), rel)


@unittest.skipIf(os.getuid() == 0, "runs as a normal user")
@unittest.skipUnless(shutil.which("sha256sum"), "sha256sum is missing")
class MoveOrderTests(unittest.TestCase):
    def moved(self, m):
        self.assertFalse(m.has("etc/systemd/system/julos-agent.service"))
        self.assertFalse(m.has("state/active/julos-agent.service"))
        self.assertFalse(m.has("etc/systemd/system/julos-agent-helper.socket"))
        self.assertTrue(m.has("state/active/rechner-agent.service"))
        unit = m.read("etc/systemd/system/rechner-agent.service")
        self.assertIn("SupplementaryGroups=docker", unit)
        self.assertIn("--role host", unit)
        words = m.read("etc/rechner-agent/permissions")
        self.assertRegex(words, r"(?m)^updates$")
        self.assertIn("wol nas 00:00:5e:00:53:01 192.0.2.255", words)
        self.assertIn("SocketUser=root", m.read("etc/systemd/system/rechner-agent-helper.socket"))
        self.assertTrue(m.has("etc/julos-agent/.moved-to-rechner"))

    def test_a_failing_enrolment_leaves_the_old_agent_running_and_a_second_run_completes(self):
        m = Machine(self)
        m.old_service(token=False)
        rc, out = m.run("--code-host", CODE, FAIL_ENROL="1")
        self.assertNotEqual(rc, 0, out)
        m.old_service_runs(self)
        self.assertFalse(m.has("etc/julos-agent/.moved-to-rechner"))
        rc, out = m.run("--code-host", CODE)
        self.assertEqual(rc, 0, out)
        self.moved(m)

    def test_a_service_that_does_not_start_leaves_the_old_agent_and_is_switched_off(self):
        m = Machine(self)
        m.old_service()
        rc, out = m.run(FAIL_START="1")
        self.assertEqual(rc, 0, out)
        m.old_service_runs(self)
        self.assertFalse(m.has("state/enabled/rechner-agent.service"))
        self.assertIn("the old julos-agent stays", out)
        rc, out = m.run()
        self.assertEqual(rc, 0, out)
        self.moved(m)

    def test_a_failing_helper_download_leaves_the_old_agent_running_and_a_second_run_completes(self):
        m = Machine(self)
        m.old_service()
        rc, out = m.run(FAIL_DOWNLOAD="rechner-agent-helper.py")
        self.assertNotEqual(rc, 0, out)
        m.old_service_runs(self)
        rc, out = m.run()
        self.assertEqual(rc, 0, out)
        self.moved(m)
        rc, out = m.run()                                  # and once more: nothing is moved again
        self.assertEqual(rc, 0, out)
        self.assertNotIn("An earlier installation", out)

    def test_a_failing_enrolment_keeps_the_helper_of_a_single_old_desktop_agent(self):
        m = Machine(self)
        m.single_agent("julos-agent", "julos")
        rc, out = m.run("--code-host", CODE, "--code-desktop", CODE, desktop=True, FAIL_ENROL="1")
        self.assertNotEqual(rc, 0, out)
        self.assertTrue(m.has(m.entry))
        self.assertTrue(m.has("etc/systemd/system/julos-agent-helper.socket"))
        self.assertTrue(m.has("state/active/julos-agent-helper.socket"))
        rc, out = m.run("--code-host", CODE, "--code-desktop", CODE, desktop=True)
        self.assertEqual(rc, 0, out)
        self.assertFalse(m.has(m.entry))
        self.assertFalse(m.has("etc/systemd/system/julos-agent-helper.socket"))
        self.assertIn("--role desktop", m.read("home/%s/.config/autostart/rechner-agent.desktop" % ME))

    def test_without_a_host_code_a_single_old_desktop_agent_with_words_is_not_touched(self):
        for args, env in (((), {}), (("--desktop",), {})):
            m = Machine(self)
            m.single_agent("julos-agent", "julos")
            before = m.read(m.entry)
            rc, out = m.run(*args, desktop=True, **env)
            self.assertEqual(rc, 0, out)
            self.assertEqual(m.read(m.entry), before, args)
            self.assertTrue(m.has("etc/systemd/system/julos-agent-helper.socket"))
            self.assertFalse(m.has("home/%s/.config/autostart/rechner-agent.desktop" % ME))
            self.assertIn("stays exactly as it is", out)

    def stays_single(self, m, out):
        self.assertNotIn("--role", m.read(m.entry), out)
        self.assertIn("SocketUser=" + ME, m.read("etc/systemd/system/rechner-agent-helper.socket"))
        self.assertFalse(m.has("etc/systemd/system/rechner-agent.service"))
        self.assertNotEqual(m.read("home/%s/.local/share/rechner/rechner-agent.py" % ME), "old\n")          # the files are updated

    def test_a_single_agent_run_again_with_sudo_stays_the_only_one(self):
        m = Machine(self)
        m.single_agent()
        rc, out = m.run(desktop=True)
        self.assertEqual(rc, 0, out)
        self.stays_single(m, out)
        self.assertIn("--code-host", out)

    def test_a_single_agent_run_again_with_desktop_stays_the_only_one(self):
        m = Machine(self)
        m.single_agent()
        rc, out = m.run("--desktop", desktop=True)
        self.assertEqual(rc, 0, out)
        self.stays_single(m, out)

    def test_a_single_agent_run_again_without_sudo_stays_the_only_one(self):
        m = Machine(self)
        m.single_agent()
        rc, out = m.run(desktop=True, FAKE_UID=str(os.getuid()), SUDO_USER="")
        self.assertEqual(rc, 0, out)
        self.stays_single(m, out)

    def test_host_next_to_a_single_agent_switches_it_once_the_service_runs(self):
        m = Machine(self)
        m.single_agent()
        rc, out = m.run("--host", "--code-host", CODE, desktop=True, FAIL_START="1")
        self.assertEqual(rc, 0, out)
        self.assertNotIn("--role", m.read(m.entry))
        self.assertIn("SocketUser=" + ME, m.read("etc/systemd/system/rechner-agent-helper.socket"))
        rc, out = m.run("--host", "--code-host", CODE, desktop=True)
        self.assertEqual(rc, 0, out)
        self.assertTrue(m.has("state/active/rechner-agent.service"))
        self.assertIn("--desktop --role desktop", m.read(m.entry))
        self.assertIn("SocketUser=root", m.read("etc/systemd/system/rechner-agent-helper.socket"))

    def test_plain_root_names_the_single_agent_it_cannot_switch(self):
        m = Machine(self)
        m.single_agent()
        rc, out = m.run("--host", "--code-host", CODE, SUDO_USER="")
        self.assertEqual(rc, 0, out)
        self.assertIn("two agents would answer", out)

    def test_uninstall_and_install_again_does_not_bring_a_removed_word_back(self):
        m = Machine(self)
        m.old_service()
        self.assertEqual(m.run()[0], 0)
        m.put("etc/rechner-agent/permissions", "wol\n")          # the owner removed "updates"
        rc, out = m.run("--host", "--uninstall")
        self.assertEqual(rc, 0, out)
        self.assertFalse(m.has("etc/rechner-agent"))
        rc, out = m.run("--code-host", CODE)
        self.assertEqual(rc, 0, out)
        words = m.read("etc/rechner-agent/permissions")
        self.assertNotRegex(words, r"(?m)^updates$")
        self.assertNotIn("wol nas", words)


if __name__ == "__main__":
    unittest.main()
