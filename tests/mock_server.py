#!/usr/bin/env python3
"""Local mock of subscription endpoint and Mihomo /configs API for testing."""
import json
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 19091
DEFAULT_SUB = sys.argv[2] if len(sys.argv) > 2 else "tests/fixtures/subscription.yaml"

state = {
    "reload_status": 204,
    "reload_sequence": [],
    "reload_count": 0,
    "last_reload": None,
    "sub_body": open(DEFAULT_SUB, "r", encoding="utf-8").read(),
    "sub_status": 200,
    "sub_hits": 0,
}


class Handler(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        sys.stderr.write("[mock] " + (fmt % args) + "\n")

    def do_GET(self):
        if self.path == "/sub":
            state["sub_hits"] += 1
            body = state["sub_body"].encode("utf-8")
            self.send_response(state["sub_status"])
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        elif self.path == "/state":
            self._json(state)
        else:
            self.send_response(404)
            self.end_headers()

    def do_PUT(self):
        if self.path.startswith("/configs"):
            n = int(self.headers.get("Content-Length", "0"))
            raw = self.rfile.read(n).decode("utf-8")
            state["reload_count"] += 1
            state["last_reload"] = {
                "path": self.path,
                "auth": self.headers.get("Authorization"),
                "body": raw,
            }
            code = state["reload_status"]
            if state["reload_sequence"]:
                code = int(state["reload_sequence"].pop(0))
            self.send_response(code)
            self.end_headers()
            if code != 204:
                self.wfile.write(b'{"error":"mock failure"}')
        elif self.path.startswith("/control"):
            n = int(self.headers.get("Content-Length", "0"))
            data = json.loads(self.rfile.read(n).decode("utf-8"))
            if "reload_status" in data:
                state["reload_status"] = int(data["reload_status"])
            if "reload_sequence" in data:
                state["reload_sequence"] = list(data["reload_sequence"])
            if "sub_status" in data:
                state["sub_status"] = int(data["sub_status"])
            if "sub_body" in data:
                state["sub_body"] = data["sub_body"]
            if "reset" in data:
                state["reload_count"] = 0
                state["last_reload"] = None
                state["sub_hits"] = 0
            self._json({"ok": True})
        else:
            self.send_response(404)
            self.end_headers()

    def _json(self, obj):
        body = json.dumps(obj, ensure_ascii=False, indent=2).encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


if __name__ == "__main__":
    ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
