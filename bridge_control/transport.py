"""HTTP framing. The client owns the connection, send permit and command lifecycle."""

import os
import re
from pathlib import Path
import http.client
import json
from typing import Any, Dict, Optional, Tuple
import urllib.error
import urllib.parse
import urllib.request


def local_grant(host, port):
    if host != "127.0.0.1" or port != 18765 or not os.getenv("LOCALAPPDATA"):
        return None
    try:
        key = (Path(os.environ["LOCALAPPDATA"]) / "ChronoArkGameBridge" / "control-18765.key").read_text("ascii")
    except (OSError, UnicodeError):
        return None
    return key if re.fullmatch("[0-9a-f]{32}", key) else None


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def request_json(
    base_url: str, read_timeout_s: float, method: str, path: str,
    body: Optional[Dict[str, Any]], timeout_s: Optional[float], raw_body_bytes: Optional[bytes],
) -> Tuple[int, Dict[str, Any]]:
    url = base_url + path
    data = None
    headers = {"Accept": "application/json"}
    if raw_body_bytes is not None:
        data = raw_body_bytes
        headers["Content-Type"] = "application/json; charset=utf-8"
    elif body is not None:
        data = json.dumps(body, ensure_ascii=False).encode("utf-8")
        headers["Content-Type"] = "application/json; charset=utf-8"

    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    if base_url == "http://127.0.0.1:18765" and method == "POST":
        key = local_grant("127.0.0.1", 18765)
        if key:
            req.add_unredirected_header("X-GameBridge-Control", key)
    eff_timeout = timeout_s if timeout_s is not None else read_timeout_s

    # Bypass system proxies for loopback 127.0.0.1 calls.
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), _NoRedirect())
    try:
        with opener.open(req, timeout=eff_timeout) as resp:
            raw = resp.read().decode("utf-8")
            return resp.status, json.loads(raw)
    except urllib.error.HTTPError as err:
        raw = err.read().decode("utf-8", errors="replace")
        try:
            parsed = json.loads(raw)
        except ValueError:
            parsed = {"ok": False, "errorCode": "HTTP_ERROR", "message": raw}
        return err.code, parsed


def action_address(base_url: str) -> Tuple[str, int, str]:
    parsed_url = urllib.parse.urlparse(base_url + "/action")
    host = parsed_url.hostname or "127.0.0.1"
    port = parsed_url.port or (443 if parsed_url.scheme == "https" else 80)
    req_path = parsed_url.path or "/action"
    if parsed_url.query:
        req_path = f"{req_path}?{parsed_url.query}"
    return host, port, req_path


def write_action(conn: http.client.HTTPConnection, req_path: str, req_bytes: bytes) -> None:
    """Write the previously authorized bytes once, inside the gate's send callback."""
    conn.putrequest("POST", req_path)
    conn.putheader("Accept", "application/json")
    conn.putheader("Content-Type", "application/json; charset=utf-8")
    conn.putheader("Content-Length", str(len(req_bytes)))
    conn.putheader("Connection", "close")
    key = local_grant(getattr(conn, "host", None), getattr(conn, "port", None))
    if key:
        conn.putheader("X-GameBridge-Control", key)
    conn.endheaders(req_bytes)


def read_action(conn: http.client.HTTPConnection) -> Tuple[int, Any]:
    resp = conn.getresponse()
    http_code = resp.status
    raw_bytes = resp.read()
    raw_text = raw_bytes.decode("utf-8", errors="strict")
    try:
        resp_body = json.loads(raw_text)
    except ValueError:
        if http_code >= 400:
            resp_body = {"ok": False, "errorCode": "HTTP_ERROR", "message": raw_text}
        else:
            raise
    return http_code, resp_body
