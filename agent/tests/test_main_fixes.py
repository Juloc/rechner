"""Tests fuer die Korrekturen im Hauptteil des Agenten (rechner-agent.py, C1 bis C14 der Pruefung vom 13.12.2026).
Kein Netz, kein echtes Signal, kein Paket: Sockets, Signale und Dateien sind ersetzt oder Wegwerfordner."""
import json
import os
import shutil
import tempfile
import threading
import unittest
from unittest import mock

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
        self.assertTrue(link.last_error is not None)


if __name__ == "__main__":
    unittest.main()
