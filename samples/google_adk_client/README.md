# Optional Google ADK caller

This optional orchestrator uses Google ADK and **a2a-sdk 1.x** to call the
Standard Harness adapter. It is not required to host, discover or test the
adapter. The lightweight direct client has moved to
[samples/a2a_client.py](../a2a_client.py).

**Data boundary:** running this orchestrator can send prompts and returned agent
content to Google. Do not use organizational or sensitive data without explicit
organizational approval. Repository checks do not run this live scenario.

## Direct client: no Google model or extra dependencies

From the repository root:

```sh
python3 -m samples.a2a_client --url http://localhost:5173
```

Set `A2A_BEARER_TOKEN` privately to a delegated access token for the adapter.
This client uses A2A 1.0, validates the discovered endpoint, maintains context
and never retries a failed invocation.

## Optional ADK setup

Use Python 3.11 or later (3.12 recommended).

```sh
python3 -m venv .venv-adk
. .venv-adk/bin/activate
pip install -r samples/google_adk_client/requirements.txt
```

Configure these environment variables privately:

| Variable | Purpose |
| --- | --- |
| `GOOGLE_API_KEY` | Approved Google API credential |
| `GOOGLE_MODEL` | Optional model override; default `gemini-2.5-flash` |
| `A2A_BASE_URL` | Adapter origin; defaults to loopback `http://localhost:5173` |
| `A2A_BEARER_TOKEN` | Delegated user token with the adapter audience and scope |

Then, from the repository root:

```sh
python3 samples/google_adk_client/client.py
```

For the ADK UI, run `adk web samples` from the repository root. The package exports
`root_agent` through [its initializer](__init__.py).

The sample pins ADK 2.12.0 and a2a-sdk 1.2.3, uses the standard card path and
non-streaming mode, and refuses to send its token to a different origin.
ADK currently marks its remote-A2A integration experimental.
Do not replace the SDK with a 0.3-only version. Restart with a refreshed user
token when it expires; do not use a shared production user token.

See [adapter authentication](../../docs/authentication.md). Live ADK delegation,
model behaviour and user-token refresh remain separate operator validation.
