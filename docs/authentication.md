# Delegated authentication for Standard Harness agents

Authentication is mandatory. This adapter accepts delegated Entra **user access
tokens** and invokes a published Standard Harness agent using the official
Copilot Studio SDK. It does not accept app-only invocation as a substitute.

## Three separate boundaries

| Boundary | Token / check |
| --- | --- |
| Client to adapter | Signed user access token for the adapter API; tenant, audience, expiry, user `oid` and configured `scp` required |
| Adapter to Copilot Studio | MSAL OBO exchanges that assertion for the SDK's Power Platform resource token |
| Agent to user-specific tools | Optional agent-level OAuthCard / `signin/tokenExchange`, only for an explicitly configured connection and resource |

An ID token is not an API access token. A managed identity or client-credentials
token does not carry a delegated user identity for the SDK path. A successful
adapter login also does not grant licenses, agent access, consent or downstream
connector permissions.

## Adapter app registration

1. Register a single-tenant API application in the agent's Entra tenant.
2. Expose an API using an Application ID URI, typically `api://<client-id>`.
3. Expose the delegated scope `Agent.Invoke` (or set `RequiredScope` to your chosen
   scope name).
4. Add the delegated **Power Platform API** permission
   `CopilotStudio.Copilots.Invoke`, and obtain the consent required by your tenant.
5. Configure a confidential-client credential for OBO: preferably a certificate
   in a protected deployment mount, or a managed/rotated client secret.
6. Configure the adapter's tenant, client ID, audience and credential according to
   the [README](../README.md#configure).

The SDK determines its resource scope from the commercial-cloud connection
settings. The token callback acquires/refreshes a token for the current request's
user assertion. MSAL token caching is memory-only; tokens are never written into
the SQLite store.

## Calling application

Register/configure the approved calling application separately. Give it delegated
permission to the adapter's exposed scope, obtain consent, and use an appropriate
user sign-in flow, normally authorization code with PKCE for a public client.

| OAuth setting | Value |
| --- | --- |
| Authorization URL | `https://login.microsoftonline.com/<tenant-id>/oauth2/v2.0/authorize` |
| Token URL | `https://login.microsoftonline.com/<tenant-id>/oauth2/v2.0/token` |
| Scope | `api://<adapter-client-id>/Agent.Invoke` |
| API audience | Adapter client ID or its configured Application ID URI |
| HTTP authorization | Bearer access token for that API |

Do not request an arbitrary Microsoft Graph token and pass it to the adapter.
Do not enable implicit grants or weaken the agent's authentication merely to
make a sample work. Token acquisition/consent remains the responsibility of the
approved client and identity administrator.

The public A2A card advertises the OAuth authorization-code flow and required
scope. Discovery itself does not authenticate or invoke an agent.

## Optional agent-level SSO

OBO transport authentication and bot-level sign-in are different. Some agents
need an additional OAuthCard exchange for user-specific downstream tools.

To opt in, configure `CopilotStudio:SsoConnectionName` with the exact approved
connection name from the Standard Harness agent. The connection's token exchange
resource must equal the adapter's configured `AzureAd:Audience`.

The adapter:

1. Recognizes an OAuth card in startup or execution activities.
2. Requires the configured connection name, matching resource URI and an exchange ID.
3. Sends one `signin/tokenExchange` invoke containing the validated caller assertion.
4. Requires a successful `invokeResponse` status of 200 and no repeated challenge.
5. Preserves text returned by the exchange when it answers the pending user message.

An absent acknowledgement, rejected exchange, resource mismatch, repeated challenge,
transport failure or unconfigured SSO connection fails explicitly. The adapter
does not resend the user message or submit an empty probe. If the agent's provider
uses a different interaction or consent flow, validate that scenario before
deployment; do not infer success from a text message or an HTTP 200 alone.

## Credential and state protection

- Never commit PFX files, certificate passwords, client secrets or bearer tokens.
- Do not paste tokens into prompts, sample commands committed to Git, or logs.
- Restrict the state directory to the service account. SQLite stores identifiers
  and receipt metadata, not credentials or conversation content.
- Rotate credentials through the deployment's approved secret-management process.
- Use a current patched .NET runtime as well as current pinned NuGet dependencies.
- No diagnostics exporter or external endpoint is enabled automatically.

## Troubleshooting

| Result | Check |
| --- | --- |
| Startup configuration error | Required metadata, exactly one OBO credential, HTTPS public endpoint and limit ranges |
| HTTP 401 | Token signature/issuer, expiry, correct adapter audience and use of an access token |
| HTTP 403 | Correct tenant, user object ID and delegated `Agent.Invoke` scope |
| Delegated sign-in/consent error | Calling-client consent, adapter's Power Platform delegated permission and published-agent access |
| Agent sign-in / SSO error | Exact connection name/resource, valid exchange ID, and real provider acknowledgement |
| Context unavailable | Same signed-in user and target agent, context not expired or invalidated |
| Duplicate message ID | A prior attempt was accepted; inspect its outcome before submitting different work |
| SQLite ownership error | Another process owns the directory; do not run multiple replicas |

Live acceptance must include the actual published agent's authentication setup,
two conversation turns and a denied-access case. Offline tests verify protocol
and enforcement mechanics, not tenant permissions or upstream feature rollout.

## References

- [Standard Harness SDK integration and supported authentication](https://learn.microsoft.com/microsoft-copilot-studio/publication-integrate-web-or-native-app-m365-agents-sdk)
- [Official Copilot Studio client setup](https://github.com/microsoft/Agents/tree/main/samples/dotnet/copilotstudio-client)
- [Microsoft identity platform OBO flow](https://learn.microsoft.com/entra/identity-platform/v2-oauth2-on-behalf-of-flow)
- [Foundry OAuth identity passthrough](https://learn.microsoft.com/azure/foundry/agents/concepts/agent-to-agent-authentication#oauth-identity-passthrough)
