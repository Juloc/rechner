"""Tests fuer die Sicherheitskorrekturen der root-Seite (Installer, root-Helfer, Zwischenablage-Helfer; docs/AGENT.md, "Security fixes of the root side").
Kein echtes Signal, kein root, kein systemd: Shell-Funktionen des Installers werden aus dem Skript geschnitten und in einer Wegwerf-Shell mit einem durchreichenden as_user
ausgefuehrt; der Helfer bekommt Wegwerf-/proc und Wegwerf-Wurzel.
"""
import os
import re
import shutil
import subprocess
import tempfile
import unittest

from test_actions import helper

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
SCRIPT = os.path.join(ROOT, "install-agent.sh")
with open(SCRIPT, encoding="utf-8") as _f:
    SCRIPT_TEXT = _f.read()


def shell_function(name):
    """Der Text einer Shell-Funktion des Installers (von 'name() {' bis zur ersten Zeile '}')."""
    m = re.search(r"^%s\(\) \{.*?^\}" % re.escape(name), SCRIPT_TEXT, re.M | re.S)
    if not m:
        m = re.search(r"^%s\(\) \{[^\n]*\}$" % re.escape(name), SCRIPT_TEXT, re.M)
    assert m, name
    return m.group(0)


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def sh(body, stdin=None, cwd=None, env=None):
    """body in `sh -eu`; as_user reicht nur durch (der Test laeuft als der Benutzer selbst, IS_ROOT=0), say schreibt auf stdout."""
    prelude = 'set -eu\nIS_ROOT=0\nas_user() { "$@"; }\nsay() { printf "%s\\n" "$*"; }\n'
    p = subprocess.run(["sh", "-c", prelude + body], input=stdin, capture_output=True, text=True, cwd=cwd, timeout=30, env=env)
    return p.returncode, p.stdout, p.stderr


class TmpCase(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def p(self, *parts):
        return os.path.join(self.tmp, *parts)

    def put(self, name, data="x\n"):
        with open(self.p(name), "w") as f:
            f.write(data)
        return self.p(name)


class UserFolderWritesTests(TmpCase):                  # D1, D2
    def test_write_user_file_replaces_a_planted_link_and_never_writes_through_it(self):
        victim = self.put("victim", "secret\n")
        os.makedirs(self.p("auto"))
        os.symlink(victim, self.p("auto", "a.desktop"))
        rc, out, err = sh(shell_function("write_user_file") + '\nprintf "[Desktop Entry]\\n" | write_user_file "%s"' % self.p("auto", "a.desktop"))
        self.assertEqual(rc, 0, err)
        self.assertEqual(read(victim), "secret\n")                          # das Ziel des Links blieb unberuehrt
        self.assertFalse(os.path.islink(self.p("auto", "a.desktop")))
        self.assertEqual(read(self.p("auto", "a.desktop")), "[Desktop Entry]\n")
        self.assertEqual(os.stat(self.p("auto", "a.desktop")).st_mode & 0o777, 0o644)
        self.assertEqual(os.listdir(self.p("auto")), ["a.desktop"])                # keine Temp-Datei bleibt liegen

    def test_write_user_file_says_unchanged_for_the_same_content_and_writes_new_content(self):
        dest = self.p("d", "u.service")
        fn = shell_function("write_user_file")
        rc, out, err = sh(fn + '\nprintf "one\\n" | write_user_file "%s"\nprintf "one\\n" | write_user_file "%s"\nprintf "two\\n" | write_user_file "%s"' % (dest, dest, dest))
        self.assertEqual(rc, 0, err)
        self.assertEqual(out.count("unchanged"), 1)
        self.assertEqual(read(dest), "two\n")

    def test_a_link_with_the_same_content_is_not_called_unchanged(self):
        target = self.put("t", "same\n")
        dest = self.p("l")
        os.symlink(target, dest)
        rc, out, err = sh(shell_function("write_user_file") + '\nprintf "same\\n" | write_user_file "%s"' % dest)
        self.assertEqual(rc, 0, err)
        self.assertNotIn("unchanged", out)
        self.assertFalse(os.path.islink(dest))

    def test_install_file_as_user_replaces_a_planted_link(self):
        victim = self.put("victim", "secret\n")
        src = self.put("src.py", "print(1)\n")
        os.makedirs(self.p("app"))
        os.symlink(victim, self.p("app", "rechner-agent.py"))
        rc, out, err = sh(shell_function("install_file_as_user") + '\ninstall_file_as_user "%s" "%s"' % (src, self.p("app", "rechner-agent.py")))
        self.assertEqual(rc, 0, err)
        self.assertEqual(read(victim), "secret\n")
        self.assertFalse(os.path.islink(self.p("app", "rechner-agent.py")))
        self.assertEqual(os.stat(self.p("app", "rechner-agent.py")).st_mode & 0o777, 0o755)

    def test_root_never_touches_a_name_in_the_users_folder(self):
        """Der Installer hat kein chown/cp/rm von root auf Namen im Ordner des Benutzers mehr (nur den Ordner selbst, nie rekursiv, nie ueber einen Link)."""
        self.assertNotRegex(SCRIPT_TEXT, r"(?m)^\s*own \"")
        self.assertNotIn('cp "$t" "$dest"', SCRIPT_TEXT)
        self.assertNotRegex(SCRIPT_TEXT, r"(?m)^\s*install -m 0755 \"\$tmp/\$f\"")
        for needle in ('as_user rm -f "$auto_path/rechner-agent.desktop"', 'as_user rm -f "$unit_path"'):
            self.assertIn(needle, SCRIPT_TEXT)
        self.assertIn('chown -h "$RUN_USER":"$RUN_GROUP" "$1"', shell_function("own_dir"))


if __name__ == "__main__":
    unittest.main()
