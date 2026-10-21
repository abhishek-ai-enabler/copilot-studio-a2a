"""Read-only service smoke checks by default; --message explicitly opts into a live agent invocation."""

import argparse
import os
import sys
from urllib.error import HTTPError, URLError

from samples.a2a_client import AgentClient, ENDPOINT


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://localhost:5173")
    parser.add_argument("--message", help="Opt in to one real agent invocation, which may consume credits or perform actions.")
    args = parser.parse_args()
    try:
        client = AgentClient(args.url, os.environ.get("A2A_BEARER_TOKEN", ""))
        assert client.request("/health/live")["status"] == "live"
        ready = client.request("/health/ready")
        assert ready["status"] == "ready" and ready["harness"] == "standard"
        assert ready["protocol"] == "1.0"
        client.discover()
        try:
            client.request(ENDPOINT, {"jsonrpc": "2.0", "id": "unauthenticated", "method": "SendMessage", "params": {}})
        except HTTPError as error:
            assert error.code == 401, f"Expected 401, got {error.code}"
        else:
            raise AssertionError("Unauthenticated invocation was not rejected.")
        print("PASS: liveness, readiness, A2A 1.0 card and mandatory authentication.")
        if args.message is not None:
            reply = client.send(args.message)
            print(f"PASS: live agent returned a validated message in context {reply.context_id}.")
        else:
            print("No agent invocation performed. Use --message only for an approved live test.")
    except (AssertionError, KeyError, ValueError, RuntimeError, URLError) as error:
        print(f"FAIL: {type(error).__name__}; inspect service configuration and diagnostics. No retry performed.", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()
