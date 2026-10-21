# Foundry portal to Standard Harness A2A

Use the current **A2A 1.0** tool to call this adapter. The old `a2a_preview`
integration targets protocol 0.3 and is not supported by version 2 of this service.

## Prerequisites

- The configured adapter is reachable over HTTPS and its public card resolves.
- The target is a published Copilot Studio Standard Harness agent.
- A Foundry project/model and permission to create a connection and agent.
- An approved OAuth client registration with delegated permission to the adapter
  API and the redirect URI required by Foundry.

## Connection

| Setting | Value |
| --- | --- |
| A2A endpoint | `https://<adapter-host>/a2a/copilot-studio` |
| Agent card | `https://<adapter-host>/.well-known/agent-card.json` (public discovery) |
| Tool | GA `a2a` / A2A 1.0 |
| Authentication | **OAuth identity passthrough** |
| Client ID / secret | Approved calling-app registration, not a user access token |
| Authorization URL | `https://login.microsoftonline.com/<tenant-id>/oauth2/v2.0/authorize` |
| Token/refresh URL | `https://login.microsoftonline.com/<tenant-id>/oauth2/v2.0/token` |
| Scope | `api://<adapter-client-id>/Agent.Invoke`, with `offline_access` if required by the client |

Create the A2A connection under the project's tools/connections, attach it to the
Foundry agent and complete the user OAuth consent experience. The signed-in
user's token must have the adapter audience and delegated scope.

Do **not** select project/agent managed identity or store one user's token as a
shared key. Those do not provide the delegated-user contract required by the
downstream Copilot Studio SDK.

Test one approved request and a follow-up. Check that the returned A2A context
continues under the same user. A failed or timed-out request must not be replayed
automatically: the Standard Harness agent may already have performed actions.

## Scope and limitations

This setup uses Foundry as a caller; it does not move the target agent out of
Copilot Studio. Live OAuth UX, tenant consent and agent access need operator
validation. The adapter's offline suite does not certify a particular Foundry
deployment or license.

- [Adapter authentication](../../docs/authentication.md)
- [Foundry A2A tool and protocol support](https://learn.microsoft.com/azure/foundry/agents/how-to/tools/agent-to-agent)
- [Foundry OAuth identity passthrough](https://learn.microsoft.com/azure/foundry/agents/concepts/agent-to-agent-authentication#oauth-identity-passthrough)
