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
7. Set the API manifest's `api.requestedAccessTokenVersion` to `2`. Using the
   v2 authorization endpoint alone does not make tokens for a v1 API into v2
   tokens; this adapter validates the tenant's v2 issuer.

The enterprise application's service principal identifies the bridge, not an
impersonated user. `Agent.Invoke` is an **exposed delegated scope**, not an
application role to assign to the SPN. A user signs in through a calling client;
the resulting access token has the bridge audience and `scp: Agent.Invoke`.
The bridge uses its own credential plus that user assertion to obtain a
different token with `CopilotStudio.Copilots.Invoke` for Power Platform. Adding
an API permission to a registration is not the same as granting consent.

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

### Local testing with the existing registration

For the explicitly approved local organizational test, the existing registration
`<api-client-guid>` already has a desktop `http://localhost`
redirect URI. It can perform interactive sign-in as well as authenticate the
bridge's confidential OBO exchange. These are separate OAuth operations: the
local public client never receives the bridge secret.

When the client requests a token for **itself**, use the GUID resource spelling
of the exposed scope rather than the `api://` resource spelling. This does not
change the agent card or grant an app-only permission:

```sh
.venv-login/bin/python -m samples.a2a_client --login \
  --tenant-id <tenant-guid> \
  --client-id <api-client-guid> \
  --scope <api-client-guid>/Agent.Invoke
```

Select your actual organizational user. The bridge must still receive a signed delegated
token with the configured tenant/audience/scope. Separate production calling
applications should request the card's `api://.../Agent.Invoke` scope with their
own client ID and approved consent. Do not give them the bridge credential.

The portal URL containing `/environments/.../bots/<bot-id>` is an authoring URL,
not an invocation endpoint. Verify the agent's schema and copy its authenticated
Microsoft 365 Agents SDK connection URL into `CopilotStudio:ConnectionUrl`.
Keep the published agent's sharing/access and any downstream connector consent
separate from Entra scope consent.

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

An Adaptive Card asking to connect or approve a connection is **not** an
`OAuthCard` token-exchange challenge. The bridge does not reinterpret its
`Action.Submit` or `Action.OpenUrlDialog` as consent or SSO. Complete the required
interaction as the actual user in a supported interactive client. Presentation-only
card extraction does not make an interactive card safe to flatten into an answer.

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
| Local client asks for `A2A_BEARER_TOKEN` | Supply an adapter user token or run the optional `--login` flow; discovery alone never signs in |
| OBO `invalid_client` | Bridge client secret **value**, not its secret ID, or certificate and expiry; verify the runtime secret binding and restart the active Container Apps revision after an approved secret update. This is not the user's `Agent.Invoke` grant |
| OBO `invalid_scope` / `unauthorized_client` | Bridge's delegated Power Platform permission and consent; consult the logged Entra correlation ID |
| Delegated sign-in/consent error | Calling-client consent, adapter's Power Platform delegated permission and published-agent access |
| Agent sign-in / SSO error | Exact connection name/resource, valid exchange ID, and real provider acknowledgement |
| Interactive card response | User connection/consent or form interaction is required; use a supported interactive client as the same user, never automatic card submission |
| Upstream HTTP 403 in bridge logs | Copilot Studio rejected the request after OBO; distinguish this from the adapter's HTTP 403. Check the environment's IP firewall as well as agent access; correlate the logged operation and service request ID. Do not assume every 403 has the same cause |
| Context unavailable | Same signed-in user and target agent, context not expired or invalidated |
| Duplicate message ID | A prior attempt was accepted; inspect its outcome before submitting different work |
| SQLite ownership error | Another process owns the directory; do not run multiple replicas |

Live acceptance must include the actual published agent's authentication setup,
two conversation turns and a denied-access case. Offline tests verify protocol
and enforcement mechanics, not tenant permissions or upstream feature rollout.

### Validate the confidential credential separately

Successful browser/PKCE acquisition of an incoming `Agent.Invoke` user token
does not validate the bridge's confidential OBO credential. Likewise, enabled
permissions, consent and unexpired registered-secret metadata do not prove that
the deployed secret contains a valid value. Correlate the bridge's sanitized
MSAL error and Entra correlation ID; never log tokens or raw provider errors.

A token-only delegated OBO exchange with the existing approved credential and
actual user can validate confidential authentication without sending an agent
prompt. It does not validate the deployed secret unless that runtime is tested,
nor does it certify agent access, user connections or useful agent responses.

For an authorized Azure Container Apps repair, keep
`CopilotStudio__AzureAd__ClientSecret` bound to the existing protected secret.
Supply the approved credential through the secret-management mechanism without
putting its value in command-line arguments, tracked files or logs. Restart the
active revision after updating the secret: already-running environment variables
and the constructed MSAL confidential client do not refresh automatically.
Then verify a fresh healthy replica and, with separate operator approval, a
single live request. Do not automatically replay prior work or add permissions
as a credential-rejection workaround.

### Live observations on 2026-10-21

Using the existing registration and an actual organizational user, not client credentials:

- The adapter accepted a v2 user access token with `Agent.Invoke`.
- OBO produced a token for `https://api.powerplatform.com` with
  `CopilotStudio.Copilots.Invoke`, preserving the same user and tenant.
- The supplied bot ID was verified in Dataverse as
  `<agent-schema-name>` in the configured environment.
- The pinned .NET SDK completed startup and a harmless message turn with HTTP
  200. The response was an Adaptive Card containing `ColumnSet`, `Column`,
  `Image`, `TextBlock`, `ActionSet`, `Action.Submit`, `Action.OpenUrlDialog` and
  `Action.OpenUrl`, with connection-related text. This is an interactive
  response, not a presentation-only card or an OAuthCard exchange.
- A subsequent startup-only diagnostic at 13:10 UTC established the cause of
  that attempt's HTTP 403: the provider identified an IP-address block. Its
  service request ID was `<correlation-id>`.
  The OBO token preserved the same organizational user and tenant and included
  `CopilotStudio.Copilots.Invoke`; no message turn was submitted.
- A read-only Dataverse query using that organizational user's delegated identity at
  13:12 UTC confirmed `enableipbasedfirewallrule=true` and
  `enableipbasedfirewallruleinauditmode=false`. IP ranges and service tags
  were configured. No firewall or authentication settings were changed.

Microsoft documents this agent-user rejection under
[Copilot Studio inbound IP firewalls](https://learn.microsoft.com/microsoft-copilot-studio/admin-network-isolation-firewall).
Valid delegated tokens do not bypass the environment's network restrictions.
The local agent card is served by this adapter without contacting Copilot
Studio, so discovery success is not evidence of permitted upstream access.

The environment/network owner should inspect **Power Platform admin center >
Security > Identity and access > IP firewall**, select **<power-platform-environment>**, and
check its configuration, including inherited environment-group rules. Verify
the source IP seen by Copilot Studio and route the adapter through an approved
corporate/VPN egress, or approve the adapter's required stable outbound CIDRs
through the normal change process. For hosted deployments, check the server's
egress, not the browser user's address. Do not disable the firewall, spoof
forwarding headers, or switch to app-only authentication to work around it.

The exact blocked source IP and reason earlier attempts sometimes succeeded
were not established. Changing egress or policy propagation are hypotheses,
not verified explanations. Do not attribute every historical 403 to the
firewall without the corresponding provider evidence.

These are historical, request-specific observations, not a claim that every
later local request remains blocked. No tenant-wide consent, agent security or
connector authentication settings were changed by those diagnostics. Do not
interpret successful card discovery, or a flattened connection prompt, as a
successful agent answer.

### Local transport-level completion at 18:13 UTC

A separately approved local test on 2026-10-21 used the existing SPN, protected
.NET user-secrets credential and expected organizational account. The current source built
with zero warnings/errors. A temporary loopback server used isolated private
SQLite state and an environment-only local AgentUrl override; hosted settings
were not modified. Exact health/discovery checks passed and anonymous POST
returned HTTP 401.

One fresh delegated request completed at `18:13:43 UTC` in `2.113` seconds with
a valid A2A agent text message and conversation/message identity. No OBO or
upstream HTTP rejection occurred on that completed request. The server was
stopped and temporary state removed afterward; no retry or response-content
persistence was performed.

This verifies a local transport-level text response, not the tested user's
bot-level authorization or the cause of the earlier IP-firewall failure.
No firewall,
credential, grant or cloud configuration was changed during this local test.
The short reply did not mention Jira/Confluence; useful capabilities answers,
business operations, other users, two-turn behavior and native-connector
acceptance remain outside this single-request verification.

### Bot-access denial found in the follow-up at 18:20 UTC

A later capabilities question exposed an important acceptance gap. Local
conversation startup returned HTTP 403, service request
`<correlation-id>`, before the question turn was dispatched.
The specific cause of this new 403 was not established.

The question was then delivered once through the deployed bridge. Its A2A text
reply explicitly denied the tested organizational admin account access to the bot. The SPN's
delegated scopes and working OBO credential do not grant an arbitrary user
permission to talk to the published agent. Confirm the intended actual user and
inspect the agent's published access/sharing and applicable user/group settings;
do not rotate the SPN credential or add app-only permissions as a workaround.

Earlier 61-character replies were checked for protocol shape, not meaningful
content, so those checks must not be used as evidence of authorized bot access.
An HTTP/JSON-RPC success containing a bot-access denial fails functional
acceptance. Inspect the actual answer in the approved interactive client without
adding response logging to the service. Retest with the intended authorized user
before claiming the connected agent works. No access grants were changed.

### Intended regular organizational user retest at 18:25 UTC

The operator explicitly selected `<operator-upn>` as the intended agent
user. The same existing SPN issued its incoming delegated token, and the account/
tenant were verified before one fresh capabilities request to the deployed bridge.
This request did not return the admin account's bot-access-denied text. Instead,
the text-only bridge classified a returned Adaptive Card as interactive and
rejected it with A2A `-32006`; no capabilities answer was delivered.

No card action was submitted and no credential, sharing, permission or deployment
setting was changed. The error is generated by the bridge's
[card guard](../Services/AdaptiveCardText.cs), not a specific Entra rejection.
It rejects any nonempty actions collection, `Action.*` (including an optional
`Action.OpenUrl`), `Input.*`, or non-null action/authentication/refresh elements.
Consequently this error alone does not prove a missing connection, required
sign-in, consent or bot permission. An ordinary answer with optional buttons
also crosses the adapter's conservative presentation-only boundary.

The exact card was not captured. Inspect it in a supported interactive client
as the same regular organizational user before choosing a fix; do not guess an SSO connection
name or add permissions from this generic error. Complete an actual connection/
consent/sign-in prompt if one is present. If the response is just an ordinary
rich answer, use agent output compatible with the text-only contract or review
explicit interactive-client support without automatically approving actions.
A conversation-specific form may not be resolved by completing a different
conversation. Full capabilities-answer acceptance remains blocked, not passed
merely because authentication or the transport succeeded.

## References

- [Standard Harness SDK integration and supported authentication](https://learn.microsoft.com/microsoft-copilot-studio/publication-integrate-web-or-native-app-m365-agents-sdk)
- [Official Copilot Studio client setup](https://github.com/microsoft/Agents/tree/main/samples/dotnet/copilotstudio-client)
- [Microsoft identity platform OBO flow](https://learn.microsoft.com/entra/identity-platform/v2-oauth2-on-behalf-of-flow)
- [Power Platform IP-firewall configuration and audit guidance](https://learn.microsoft.com/power-platform/admin/ip-firewall)
- [Foundry OAuth identity passthrough](https://learn.microsoft.com/azure/foundry/agents/concepts/agent-to-agent-authentication#oauth-identity-passthrough)
