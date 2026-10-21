"""Dependency-free, text-only A2A 1.0 client. Run from the repository root as a module."""

from __future__ import annotations

import argparse
from dataclasses import dataclass
import json
import os
import sys
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
import uuid

ENDPOINT = "/a2a/copilot-studio"
MAX_RESPONSE_BYTES = 262144


class NoRedirects(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


@dataclass(frozen=True)
class Reply:
    text: str
    context_id: str
    message_id: str


class AgentClient:
    def __init__(self, base_url: str, token: str = "") -> None:
        parsed = urlsplit(base_url)
        if (
            not parsed.hostname
            or parsed.username
            or parsed.password
            or parsed.query
            or parsed.fragment
            or parsed.path not in ("", "/")
            or (
                parsed.scheme != "https"
                and not (parsed.scheme == "http" and parsed.hostname in ("localhost", "127.0.0.1", "::1"))
            )
        ):
            raise ValueError("Use the server's HTTPS origin, or loopback HTTP for development.")
        self.base_url = base_url.rstrip("/")
        self._token = token
        self._opener = build_opener(NoRedirects)

    def request(self, path: str, payload: dict | None = None, authenticated: bool = False) -> dict:
        if not path.startswith("/") or path.startswith("//"):
            raise ValueError("A server-relative path is required.")
        headers = {"Accept": "application/json", "A2A-Version": "1.0"}
        if authenticated:
            if not self._token:
                raise ValueError("Set A2A_BEARER_TOKEN to a delegated access token for this adapter.")
            headers["Authorization"] = f"Bearer {self._token}"
        data = None if payload is None else json.dumps(payload).encode()
        if data is not None:
            headers["Content-Type"] = "application/json"
        request = Request(self.base_url + path, data=data, headers=headers)
        with self._opener.open(request, timeout=70) as response:
            body = response.read(MAX_RESPONSE_BYTES + 1)
        if len(body) > MAX_RESPONSE_BYTES:
            raise RuntimeError("Server response exceeds the client byte limit.")
        result = json.loads(body)
        if not isinstance(result, dict):
            raise RuntimeError("Expected a JSON object.")
        return result

    def discover(self) -> dict:
        card = self.request("/.well-known/agent-card.json")
        expected = self.base_url + ENDPOINT
        if not any(
            interface.get("protocolBinding") == "JSONRPC"
            and interface.get("protocolVersion") == "1.0"
            and interface.get("url") == expected
            for interface in card.get("supportedInterfaces", [])
        ):
            raise RuntimeError("No matching A2A 1.0 JSON-RPC interface at the configured origin.")
        if not card.get("skills") or not card.get("securityRequirements") or not card.get("securitySchemes"):
            raise RuntimeError("The agent card is missing skills or authentication metadata.")
        return card

    def send(self, text: str, context_id: str | None = None) -> Reply:
        message = {"role": "ROLE_USER", "messageId": uuid.uuid4().hex, "parts": [{"text": text}]}
        if context_id:
            message["contextId"] = context_id
        rpc_id = uuid.uuid4().hex
        result = self.request(
            ENDPOINT,
            {"jsonrpc": "2.0", "id": rpc_id, "method": "SendMessage", "params": {"message": message}},
            authenticated=True,
        )
        if result.get("id") != rpc_id or result.get("jsonrpc") != "2.0":
            raise RuntimeError("Response does not match the JSON-RPC request.")
        if "error" in result:
            raise RuntimeError(f"A2A error {result['error'].get('code')}; invocation was not retried.")
        response = result.get("result", {}).get("message", {})
        parts = response.get("parts", [])
        if (
            response.get("role") != "ROLE_AGENT"
            or not response.get("contextId")
            or not response.get("messageId")
            or not parts
            or any(not isinstance(part.get("text"), str) or not part["text"] for part in parts)
        ):
            raise RuntimeError("Expected an A2A agent message containing text and conversation identity.")
        return Reply("\n".join(part["text"] for part in parts), response["contextId"], response["messageId"])


def main() -> None:
    parser = argparse.ArgumentParser(description="Call the Standard Harness A2A 1.0 adapter; requests may consume Copilot credits.")
    parser.add_argument("--url", default="http://localhost:5173")
    parser.add_argument("--message", help="Send one message instead of entering interactive mode.")
    parser.add_argument("--context", help="Continue a previously returned context owned by this user.")
    args = parser.parse_args()
    try:
        client = AgentClient(args.url, os.environ.get("A2A_BEARER_TOKEN", ""))
        card = client.discover()
        print(f"Connected to: {card['name']}")
        context = args.context
        while True:
            text = args.message if args.message is not None else input("You (quit to exit): ").strip()
            if not text or text.lower() in ("quit", "exit"):
                return
            reply = client.send(text, context)
            context = reply.context_id
            print(f"Agent: {reply.text}")
            if args.message is not None:
                print(f"Context: {context}")
                return
    except HTTPError as error:
        print(f"HTTP {error.code}; check authentication, limits and service health. No retry performed.", file=sys.stderr)
        sys.exit(1)
    except (URLError, ValueError, RuntimeError) as error:
        print(f"Client failed ({type(error).__name__}). Check URL, configuration and the A2A contract. No retry performed.", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()
