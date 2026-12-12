"""Create a real response timeout without racing loopback connection setup."""

from contextlib import contextmanager
import socket
from threading import Event
from unittest.mock import patch

from bridge_control import transport


@contextmanager
def stalled_response(received: Event, release: Event):
    """The server records the POST first and withholds its response until cleanup."""
    read_action = transport.read_action
    timed_out = Event()

    def read_stalled_post(conn):
        if not received.wait(timeout=3):
            raise AssertionError("Mock server did not receive the entire POST")
        conn.sock.settimeout(0.08)
        try:
            return read_action(conn)
        except socket.timeout:
            timed_out.set()
            raise

    try:
        with patch.object(transport, "read_action", read_stalled_post):
            yield timed_out
    finally:
        release.set()
