#!/usr/bin/env python3
"""Hearthstone Access Enhanced: problem report relay.

Players' games upload a report (a zip of their logs) here; the mod author's PC collects it and
the report is deleted. Reports are only ever held in memory: nothing is written to disk, and a
restart drops anything not collected yet.

  POST   /report          a report from a game (header X-HSA-Key: the submit key)
  GET    /inbox           the waiting reports, as JSON          (Authorization: Bearer <owner token>)
  GET    /inbox/<id>      one report's zip                       (owner)
  DELETE /inbox/<id>      the report is gone                     (owner)

Configuration: relay.conf next to this file (JSON): port, cert, key, owner_token, submit_key.
Standard library only.
"""
import base64
import hmac
import io
import json
import os
import secrets
import ssl
import sys
import threading
import time
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HERE = os.path.dirname(os.path.abspath(__file__))
CONF = json.load(open(os.path.join(HERE, "relay.conf"), encoding="utf-8"))

MAX_REPORT = 20 * 1024 * 1024        # one report
MAX_TOTAL = 300 * 1024 * 1024        # everything waiting
MAX_REPORTS = 100
KEEP_SECONDS = 30 * 24 * 3600        # uncollected reports go after 30 days
PER_IP_HOUR = 6                      # reports one address may send in an hour

lock = threading.Lock()
reports = {}                          # id -> dict(time, name, note, ip, data)
recent = {}                           # ip -> [times]
inflight_count = 0
inflight_bytes = 0
inflight_ip = {}                      # ip -> active POST count


def log(text):
    print(time.strftime("%Y-%m-%d %H:%M:%S"), text, flush=True)


def decode_header(value, limit):
    """A base64 UTF-8 header from the game, cut to a length; '' when absent or bad."""
    if not value:
        return ""
    try:
        text = base64.b64decode(value, validate=True).decode("utf-8", "replace")
        text = "".join(ch for ch in text if ord(ch) >= 32 and ord(ch) != 127)
        return text[:limit]
    except Exception:
        return ""


def expire():
    now = time.time()
    for rid in [r for r, v in reports.items() if now - v["time"] > KEEP_SECONDS]:
        del reports[rid]
    for ip in list(recent):
        recent[ip] = [t for t in recent[ip] if now - t < 3600]
        if not recent[ip]:
            del recent[ip]


class Handler(BaseHTTPRequestHandler):
    server_version = "hsa-report-relay"
    sys_version = ""
    timeout = 60  # a stalled upload is dropped

    def setup(self):
        self._handshake_ok = True
        super().setup()
        try:
            self.connection.do_handshake()
        except (ssl.SSLError, OSError):
            self._handshake_ok = False
            self.close_connection = True

    def handle(self):
        if not getattr(self, "_handshake_ok", True):
            return
        super().handle()

    def log_message(self, fmt, *args):
        pass  # no per-request logs: they would carry players' addresses

    def reply(self, code, body=b"", ctype="text/plain; charset=utf-8"):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        if body:
            self.wfile.write(body)

    def owner(self):
        auth = self.headers.get("Authorization", "")
        return auth.startswith("Bearer ") and hmac.compare_digest(auth[7:], CONF["owner_token"])

    def do_POST(self):
        if self.path != "/report":
            return self.reply(404)
        if not hmac.compare_digest(self.headers.get("X-HSA-Key", ""), CONF["submit_key"]):
            return self.reply(403)
        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            return self.reply(400)
        if length <= 0 or length > MAX_REPORT:
            return self.reply(413, b"too large")
        ip = self.client_address[0]
        global inflight_count, inflight_bytes
        with lock:
            expire()
            if len(recent.get(ip, [])) + inflight_ip.get(ip, 0) >= PER_IP_HOUR:
                return self.reply(429, b"too many reports, try later")
            total = sum(len(v["data"]) for v in reports.values())
            if len(reports) + inflight_count >= MAX_REPORTS or total + inflight_bytes + length > MAX_TOTAL:
                return self.reply(507, b"inbox full")
            inflight_count += 1
            inflight_bytes += length
            inflight_ip[ip] = inflight_ip.get(ip, 0) + 1
        try:
            data = self.rfile.read(length)
            if len(data) != length or not data.startswith(b"PK"):
                return self.reply(400)
            try:
                with zipfile.ZipFile(io.BytesIO(data)) as zf:
                    if not zf.namelist():
                        return self.reply(400)
            except zipfile.BadZipFile:
                return self.reply(400)
            rid = secrets.token_hex(8)
            with lock:
                reports[rid] = {
                    "time": time.time(),
                    "name": decode_header(self.headers.get("X-HSA-Name"), 80),
                    "note": decode_header(self.headers.get("X-HSA-Note"), 300),
                    "version": decode_header(self.headers.get("X-HSA-Version"), 40),
                    "data": data,
                }
                recent.setdefault(ip, []).append(time.time())
                waiting = len(reports)
        finally:
            with lock:
                inflight_count -= 1
                inflight_bytes -= length
                left = inflight_ip.get(ip, 1) - 1
                if left <= 0:
                    inflight_ip.pop(ip, None)
                else:
                    inflight_ip[ip] = left
        log(f"report {rid}: {len(data)} bytes ({waiting} waiting)")
        self.reply(200, b"ok")

    def do_GET(self):
        if not self.owner():
            return self.reply(404)
        body = None
        ctype = None
        with lock:
            expire()
            if self.path == "/inbox":
                items = [{"id": r, "time": int(v["time"]), "name": v["name"], "note": v["note"],
                          "version": v["version"], "size": len(v["data"])} for r, v in reports.items()]
                body = json.dumps(items).encode()
                ctype = "application/json"
            elif self.path.startswith("/inbox/"):
                item = reports.get(self.path[7:])
                if item is not None:
                    body = item["data"]
                    ctype = "application/zip"
        if body is not None:
            return self.reply(200, body, ctype)
        self.reply(404)

    def do_DELETE(self):
        if not self.owner() or not self.path.startswith("/inbox/"):
            return self.reply(404)
        with lock:
            gone = reports.pop(self.path[7:], None)
        if gone is not None:
            log(f"report {self.path[7:]} collected")
        self.reply(200 if gone else 404)


def main():
    server = ThreadingHTTPServer(("0.0.0.0", int(CONF["port"])), Handler)
    server.daemon_threads = True
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2
    ctx.load_cert_chain(os.path.join(HERE, CONF["cert"]), os.path.join(HERE, CONF["key"]))
    server.socket = ctx.wrap_socket(server.socket, server_side=True, do_handshake_on_connect=False)
    log(f"listening on {CONF['port']}")
    server.serve_forever()


if __name__ == "__main__":
    sys.exit(main())
