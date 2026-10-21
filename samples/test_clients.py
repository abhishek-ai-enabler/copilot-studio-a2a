"""Offline wire-contract checks for the dependency-free client."""

import json
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread
import unittest

from samples.a2a_client import AgentClient, ClientError


class ClientTests(unittest.TestCase):
    def setUp(self) -> None:
        self.requests = []
        self.fail = False
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, format, *args):
                pass

            def do_GET(self):
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(json.dumps({
                    "name": "offline",
                    "supportedInterfaces": [{"url": owner.url + "/a2a/copilot-studio", "protocolVersion": "1.0", "protocolBinding": "JSONRPC"}],
                    "skills": [{"id": "sample"}],
                    "securitySchemes": {"entra": {}},
                    "securityRequirements": [{"schemes": {"entra": {"list": ["scope"]}}}],
                }).encode())

            def do_POST(self):
                payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                owner.requests.append((dict(self.headers), payload))
                response = {"jsonrpc": "2.0", "id": payload["id"]}
                if owner.fail:
                    response["error"] = {"code": -32603, "message": "backend failed"}
                else:
                    response["result"] = {"message": {
                        "role": "ROLE_AGENT", "messageId": "answer-id", "contextId": "context-id",
                        "parts": [{"text": "first answer"}, {"text": "second answer"}],
                    }}
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(json.dumps(response).encode())

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self.server.server_port}"
        self.thread = Thread(target=self.server.serve_forever)
        self.thread.start()

    def tearDown(self) -> None:
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()

    def test_discovery_send_and_continuation(self):
        client = AgentClient(self.url, "offline-placeholder")
        self.assertEqual("offline", client.discover()["name"])
        reply = client.send("first")
        self.assertEqual("first answer\nsecond answer", reply.text)
        client.send("second", reply.context_id)
        headers, body = self.requests[1]
        self.assertEqual("Bearer offline-placeholder", headers["Authorization"])
        self.assertEqual("1.0", headers["A2A-Version"])
        self.assertEqual("SendMessage", body["method"])
        self.assertEqual("ROLE_USER", body["params"]["message"]["role"])
        self.assertEqual("context-id", body["params"]["message"]["contextId"])
        self.assertNotEqual(self.requests[0][1]["params"]["message"]["messageId"], body["params"]["message"]["messageId"])

    def test_failure_is_not_retried_or_returned_as_text(self):
        self.fail = True
        with self.assertRaisesRegex(RuntimeError, "A2A error -32603: backend failed"):
            AgentClient(self.url, "offline-placeholder").send("test")
        self.assertEqual(1, len(self.requests))

    def test_missing_credentials_fail_before_post(self):
        with self.assertRaisesRegex(ClientError, "A2A_BEARER_TOKEN.*--login"):
            AgentClient(self.url).send("test")
        self.assertEqual([], self.requests)

    def test_insecure_remote_url_is_rejected(self):
        with self.assertRaises(ValueError):
            AgentClient("http://example.org")


if __name__ == "__main__":
    unittest.main()
