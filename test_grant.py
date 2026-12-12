import os
import tempfile
from pathlib import Path
import unittest
from unittest.mock import Mock, patch

from bridge_control.transport import local_grant, write_action


class GrantTransportTest(unittest.TestCase):
    def test_local_credential_scope(self):
        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, LOCALAPPDATA=directory):
            file = Path(directory)/"ChronoArkGameBridge"/"control-18765.key"
            file.parent.mkdir()
            self.assertIsNone(local_grant("127.0.0.1", 18765))
            file.write_text("a"*32+"\n")
            self.assertIsNone(local_grant("127.0.0.1", 18765))
            file.write_text("b"*32)
            for host, port, expected in [("127.0.0.1", 18765, True), ("127.0.0.1", 18766, False),
                                          ("example.org", 18765, False)]:
                conn = Mock(host=host, port=port)
                write_action(conn, "/action", b"{}")
                headers = dict(c.args for c in conn.putheader.call_args_list)
                self.assertEqual(headers.get("X-GameBridge-Control"), "b"*32 if expected else None)
                conn.endheaders.assert_called_once_with(b"{}")
