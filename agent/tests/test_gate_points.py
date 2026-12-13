"""Tests fuer die letzten Punkte des Tores (Agent 0.17.0): Installer-Pruefungen als Shell-Funktionen, Helfer und Agent mit Wegwerf-/proc, nie ein echtes Signal, kein root.
Der Installer selbst wird nie echt gestartet (nur Trockenlauf oder aus dem Skript geschnittene Funktionen)."""
import unittest

from test_root_fixes import TmpCase, sh, shell_function


class RootNeedsOfADesktopReRunTests(TmpCase):                       # Punkt 2
    def check(self, mode="desktop", named="", words="", need_helper=0):
        body = 'DRY=0 UNINSTALL=0 IS_ROOT=0 MODE=%s NAMED_WORDS="%s" WORDS="%s" NEED_HELPER=%d DESK_USER="$(id -un)"\n' % (mode, named, words, need_helper)
        body += 'die() { printf "error: %s\\n" "$*" >&2; exit 1; }\n' + shell_function("check_root_needs")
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

    def test_a_dry_run_is_not_checked(self):
        body = 'DRY=1 UNINSTALL=0 IS_ROOT=0 MODE=host NAMED_WORDS="x" WORDS="x" NEED_HELPER=1\ndie() { exit 1; }\n'
        rc, out, err = sh(body + shell_function("check_root_needs") + '\ncheck_root_needs')
        self.assertEqual(rc, 0, err)


if __name__ == "__main__":
    unittest.main()
