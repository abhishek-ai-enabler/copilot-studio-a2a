# Foundry Python SDK caller

This optional sample creates a temporary Foundry agent version with **`A2ATool`**
(A2A 1.0), talks to the configured Standard Harness adapter and deletes the sample
agent version on exit. It can incur model/Copilot charges and invoke agent actions.
Run it only against an approved test environment.

## Setup

1. Configure the adapter and its published Standard Harness target.
2. Create an A2A 1.0 connection with **OAuth identity passthrough**, following the
   [portal guide](../azure_foundry_portal/README.md).
3. Use a private virtual environment:

   Use Python 3.11 or later (3.12 recommended).

   ```sh
   python3 -m venv .venv-foundry
   . .venv-foundry/bin/activate
   pip install -r samples/azure_foundry_sdk/requirements.txt
   ```

4. Configure the project and connection:

   ```sh
   export FOUNDRY_PROJECT_ENDPOINT="https://<resource>.services.ai.azure.com/api/projects/<project>"
   export A2A_CONNECTION_NAME="standard-harness-a2a"
   export FOUNDRY_MODEL="<approved-model-deployment>"
   python3 samples/azure_foundry_sdk/client.py
   ```

`DefaultAzureCredential` authenticates the Python client to **Foundry project
management**. It does not replace the separate delegated OAuth identity needed
by the A2A connection. Complete consent in a supported Foundry client/portal
experience; a plain terminal does not implement a browser-based consent UI.

The sample retains `previous_response_id` between turns, uses the new response
chain, and stops on failure rather than retrying uncertain tool execution. Use
a dedicated sample agent name, not an existing production agent name.

## Validation

The repository's .NET tests verify A2A 1.0 wire compatibility without cloud calls.
This optional Foundry scenario requires a live, authorized integration check;
syntax/import validation alone does not prove tenant consent or agent execution.

See [requirements](requirements.txt), [client](client.py), and
[Microsoft's current A2A tool documentation](https://learn.microsoft.com/azure/foundry/agents/how-to/tools/agent-to-agent).
