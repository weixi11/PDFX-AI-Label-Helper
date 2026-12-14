"""Local, synthetic Responses API for the tests. Never shipped in the plugin."""
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import sys


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, payload, code=200):
        data = json.dumps(payload).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        self.reply({"data": [{"id": "vision"}]})

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if body["model"] == "invalid":
            return self.reply({"error":{"message":self.headers["Authorization"]}}, 403)
        image = body["input"][0]["content"][1]["image_url"]
        if body["model"] == "unverified":
            group = dict(source_text="unclear", confidence="high", review_required=False,
                         above_results=["WP(R)/CI/80/8.888/"])
            return self.reply({"output_text": json.dumps({"groups": [group]})})
        if body["model"] == "capture-prompt":
            self.server.prompts.append(body["input"][0]["content"][0]["text"])
        if body["model"] == "capture-reasoning":
            self.server.reasoning_requests.append(body.get("reasoning"))
        if body["model"] == "reject-none-reasoning":
            self.server.reasoning_requests.append(body.get("reasoning"))
            if isinstance(body.get("reasoning"), dict) and body["reasoning"].get("effort") == "none":
                return self.reply({"error": {"message": "Unsupported reasoning effort: none"}}, 400)
        if body["model"] == "reject-all-reasoning":
            self.server.reasoning_requests.append(body.get("reasoning"))
            if "reasoning" in body:
                return self.reply({"error": {"message": "Unsupported parameter: reasoning"}}, 400)
        if not image.startswith("data:image/"):
            return self.reply({}, 400)
        segment = dict(system="VP", diameter="100", zone="above", material="DI",
                       start=dict(point="F/A", floor=""), end=dict(point="T/B", floor=""))
        group = dict(source_text="100 VP F/A TO T/B", confidence="high",
                     segments=[segment], warnings=[], above_results=[], below_results=[])
        self.reply({"output_text": json.dumps({"groups": [group]})})


if __name__ == "__main__":
    with HTTPServer(("127.0.0.1",0),Handler) as server:
        Path(sys.argv[1]).write_text(str(server.server_port))
        server.timeout = 45
        server.handle_request()
