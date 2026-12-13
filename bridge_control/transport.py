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


def loopback_url(base_url):
    match = re.fullmatch(r"http://(?:127\.0\.0\.1|localhost):([0-9]{1,5})", base_url)
    return f"http://127.0.0.1:{match[1]}" if match else None


def local_grant(host, port):
    if (host not in ("127.0.0.1", "localhost") or type(port) is not int
            or not 18765 <= port <= 18774 or not os.getenv("LOCALAPPDATA")):
        return None
    file = Path(os.environ["LOCALAPPDATA"]) / "ChronoArkGameBridge" / f"control-{port}.key"
    try:
        record = json.loads(file.read_text("ascii"))
    except (OSError, ValueError):
        return None
    if (isinstance(record, dict) and record.get("httpPort") == port
            and all(isinstance(record.get(k), str) and re.fullmatch("[0-9a-f]{32}", record[k])
                    for k in ("token", "sessionId", "grantId"))
            and isinstance(record.get("writeSlot"), str) and re.fullmatch("Save[1-9][0-9]*", record["writeSlot"])):
        return record
    return None


def grant_for(base_url):
    local = loopback_url(base_url)
    return local_grant("127.0.0.1", int(local.rsplit(":", 1)[1])) if local else None


def verified_key(record, health):
    if (record and isinstance(health, dict) and health.get("ok") is True
            and health.get("requiresPlayerGrant") is True
            and all(health.get(k) == record[k] for k in ("httpPort", "sessionId", "writeSlot", "grantId"))):
        return record["token"]
    return None


def verify_connection(conn, record):
    """Only the socket that answered health may carry the credential."""
    conn.auto_open = False
    conn.request("GET", "/health", headers={"Accept": "application/json"})
    response = conn.getresponse()
    health = json.loads(response.read())
    if (response.status != 200 or response.will_close or conn.sock is None
            or not verified_key(record, health)):
        return None
    return health


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def request_json(
    base_url: str, read_timeout_s: float, method: str, path: str,
    body: Optional[Dict[str, Any]], timeout_s: Optional[float], raw_body_bytes: Optional[bytes],
) -> Tuple[int, Dict[str, Any]]:
    base_url = loopback_url(base_url) or base_url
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
    record = grant_for(base_url) if method == "POST" and path.startswith("/inspect-tooltip?") else None
    if record and urllib.parse.parse_qs(urllib.parse.urlsplit(path).query).get("view") == ["native"]:
        conn = http.client.HTTPConnection("127.0.0.1", record["httpPort"], timeout=timeout_s or read_timeout_s)
        try:
            conn.connect()
            if not verify_connection(conn, record):
                return 403, {"ok": False, "errorCode": "PLAYER_GRANT_REQUIRED"}
            headers.update({"X-GameBridge-Control": record["token"], "Connection": "close"})
            conn.request("POST", path, body=data, headers=headers)
            return read_action(conn)
        finally:
            conn.close()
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


def write_action(conn: http.client.HTTPConnection, req_path: str, req_bytes: bytes, grant=None) -> None:
    """Write the previously authorized bytes once, inside the gate's send callback."""
    conn.putrequest("POST", req_path)
    conn.putheader("Accept", "application/json")
    conn.putheader("Content-Type", "application/json; charset=utf-8")
    conn.putheader("Content-Length", str(len(req_bytes)))
    conn.putheader("Connection", "close")
    if (grant and req_path == "/action" and conn.host == "127.0.0.1"
            and conn.port == grant["httpPort"]):
        conn.putheader("X-GameBridge-Control", grant["token"])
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
