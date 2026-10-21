# Copilot Studio Standard Harness A2A Adapter

A small .NET 10 service exposing a **published Copilot Studio Standard Harness
agent** through **A2A 1.0 JSON-RPC**. It provides a discoverable agent card,
delegated Entra user authentication, bounded text-only invocation, and persistent
multi-turn conversation mapping.

```text
A2A client -> ASP.NET Core + A2A SDK -> official Copilot Studio client -> Standard Harness agent
                    |
                    +-- local SQLite: caller-bound contexts and duplicate-message receipts
```

There is no additional model, Agent Framework orchestration layer, Direct Line
backend, or anonymous/app-only invocation mode.

## Supported contract

| Area | Behaviour |
| --- | --- |
| Target | One published Standard Harness agent per service configuration |
| Protocol | A2A 1.0, JSON-RPC `SendMessage`, `ROLE_USER` / `ROLE_AGENT`, text parts |
| Discovery | `/.well-known/agent-card.json` and `/a2a/copilot-studio/.well-known/agent-card.json` |
| Invocation | `POST /a2a/copilot-studio`, mandatory delegated Entra user access token |
| Response | Immediate `result.message`; backend failures are JSON-RPC errors, never successful assistant text |
| Continuity | Returned `contextId` maps to a Copilot conversation and is bound to tenant/user and target agent |
| Persistence | Local SQLite on a persistent volume; **one process/replica**, with an exclusive ownership lock |
| Duplicate protection | Reusing an accepted `messageId` is rejected within the receipt retention window, including after restart |
| Modalities | Text input/output; optional presentation-only Adaptive Card text extraction; files, interactive cards and unsupported rich content fail explicitly |
| Unsupported | A2A 0.3, tasks, streaming, background execution, push notifications, extended cards and sovereign clouds |
| SDK maturity | Copilot client is pinned; the standalone A2A .NET package is still a preview dependency |

An agent card describes an actual A2A endpoint; it cannot make an SDK or Direct
Line URL speak A2A. Skills are reviewed configuration, not an automatic export of
private topics or agent instructions.

## Prerequisites

- A maintained .NET 10 SDK/runtime with current servicing updates.
- Python 3.9+ for the dependency-free client/tests; a maintained Python with OpenSSL
  for optional MSAL browser sign-in; Python 3.11+ for optional SDK samples.
- A published Standard Harness agent and its environment ID and schema name.
- An Entra API registration for this adapter, an exposed delegated scope, and
  consent for `CopilotStudio.Copilots.Invoke` on Power Platform API.
- A client capable of acquiring a **user access token for the adapter's API**.
- A private writable local directory on persistent storage, outside source control.

The Copilot SDK invocation path requires a delegated user identity. A managed
identity or client-credentials token at the A2A boundary is not a replacement for
that user. See [authentication](docs/authentication.md).

## Configure

Run commands from this repository directory. Set non-secret agent metadata and
review the sample skill in [appsettings.json](appsettings.json) for your agent.
Use user secrets locally; do not put tokens, passwords or certificates in Git.

```sh
dotnet user-secrets set "CopilotStudio:EnvironmentId" "<environment-id>"
dotnet user-secrets set "CopilotStudio:SchemaName" "<published-agent-schema-name>"
dotnet user-secrets set "CopilotStudio:AzureAd:TenantId" "<tenant-guid>"
dotnet user-secrets set "CopilotStudio:AzureAd:ClientId" "<adapter-application-guid>"
dotnet user-secrets set "CopilotStudio:AzureAd:Audience" "api://<adapter-application-guid>"
dotnet user-secrets set "CopilotStudio:AzureAd:ClientSecret" "<local-development-secret>"
```

The confidential-client credential is used for OBO, not app-only agent
invocation. A PFX certificate is supported instead of a client secret:

```sh
dotnet user-secrets remove "CopilotStudio:AzureAd:ClientSecret"
dotnet user-secrets set "CopilotStudio:AzureAd:CertificatePath" "/private/path/obo.pfx"
dotnet user-secrets set "CopilotStudio:AzureAd:CertificatePassword" "<pfx-password>"
```

Configure **exactly one** secret or certificate. For production, use a secret
provider or protected environment variables (section separators become `__`),
and mount the certificate privately if used. Configure:

| Setting | Purpose |
| --- | --- |
| `CopilotStudio:EnvironmentId` | Published agent's Power Platform environment |
| `CopilotStudio:SchemaName` | Published agent's schema name |
| `CopilotStudio:ConnectionUrl` | Optional exact Microsoft 365 Agents SDK channel URL; empty uses SDK endpoint discovery |
| `CopilotStudio:AzureAd:TenantId` / `ClientId` | Single tenant and adapter API registration |
| `CopilotStudio:AzureAd:Audience` | Adapter Application ID URI; also supplies the public OAuth scope URI |
| `CopilotStudio:AzureAd:RequiredScope` | Exposed delegated scope name; default `Agent.Invoke` |
| `CopilotStudio:SsoConnectionName` | Optional approved bot-level OAuth connection; empty disables token forwarding |
| `CopilotStudio:RenderAdaptiveCardText` | Opt in to bounded text extraction from presentation-only Adaptive Cards; enabled for the configured agent |
| `A2A:AgentUrl` | Public HTTPS invocation URL, ending in `/a2a/copilot-studio` |
| `A2A:AgentName` / `AgentDescription` / `AgentVersion` | Public integration metadata |
| `A2A:Skills` | Reviewed skill IDs, names, descriptions, tags and examples |
| `State:Directory` | Private local persistent directory; default `data` |

Only commercial Power Platform endpoints are supported. Configuration is
validated before listening; incomplete credentials, invalid limits, invalid
metadata and wrong endpoint paths fail explicitly.

When the published agent supplies a Microsoft 365 Agents SDK channel URL, set
`CopilotStudio:ConnectionUrl` to that URL to use the official SDK's explicit
connection mode instead of endpoint discovery. The URL must use HTTPS, match the
configured commercial-cloud environment and schema, and use the authenticated
`/copilotstudio/dataverse-backed/authenticated/bots/<schema>/conversations`
path with `api-version=2022-03-01-preview`. Credentials and delegated OBO remain
mandatory. There is no automatic discovery-to-channel fallback or invocation retry.
Changing this URL isolates persisted conversation mappings from the previous target.

### Bounds

| Setting | Default | Meaning |
| --- | ---: | --- |
| `Limits:TimeoutSeconds` | 60 | Invocation deadline covering SDK discovery, OBO, startup, SSO, execution and state updates; body upload has its own bounded read deadline |
| `Limits:MaxRequestBytes` | 65536 | HTTP request body ceiling, including chunked bodies |
| `Limits:MaxInputCharacters` | 16000 | Combined input text ceiling |
| `Limits:MaxOutputCharacters` | 64000 | Aggregate activity text / final answer ceiling |
| `Limits:MaxResponseBytes` | 2097152 | Ceiling per upstream HTTP response, including SSE framing |
| `Limits:MaxActivities` | 256 | Activity ceiling across startup, answer and SSO for one invocation |
| `Limits:ConcurrentRequests` | 8 | Global in-flight invocation ceiling; no queue |
| `Limits:RequestsPerMinute` | 30 | Per-authenticated-user fixed-window limit |
| `State:IdleMinutes` | 60 | Idle conversation retention |
| `State:MaxConversations` | 1000 | Maximum stored contexts; active contexts are not evicted |
| `State:MaxReceipts` | 10000 | Maximum accepted-message receipts |

Receipt retention is idle retention plus the maximum invocation timeout. Expired
rows are reclaimed when accepting work. Capacity exhaustion is explicit; the
service does not silently evict active work or replay an invocation.

## Run locally

```sh
dotnet restore copilot-studio-a2a.sln --locked-mode
dotnet run --project CopilotStudioA2A.csproj --no-launch-profile -- \
  --environment Development --urls http://localhost:5173
```

The development settings allow a loopback HTTP card URL. Production requires an
HTTPS public URL. The listener can sit behind an approved TLS-terminating proxy;
the configured public URL, not an untrusted forwarded host header, defines the
card's endpoint.

| Endpoint | Access | Purpose |
| --- | --- | --- |
| `/.well-known/agent-card.json` | Public | A2A 1.0 card with skills and OAuth requirements |
| `/a2a/copilot-studio/.well-known/agent-card.json` | Public | Same card relative to the agent endpoint |
| `/a2a/copilot-studio` | Delegated user | A2A JSON-RPC |
| `/health/live` | Public | Process liveness |
| `/health/ready` | Public | Validated configuration and SQLite query availability |

Readiness does **not** sign in, consume credits, or certify live Copilot access.
There is no Swagger endpoint: the A2A card and SDK protocol schemas define this
service's public contract.

## Invoke and continue

Set `A2A_BEARER_TOKEN` locally to an approved delegated **access token**, not an
ID token, for `api://<adapter-application-guid>/Agent.Invoke`. Never paste the
token into chat or commit it.

Alternatively, use browser sign-in with MSAL (authorization code with PKCE):

```sh
python3 -m venv .venv-login
.venv-login/bin/python -m pip install -r samples/requirements-login.txt
.venv-login/bin/python -m samples.a2a_client --login \
  --tenant-id "<tenant-guid>" --client-id "<approved-public-client-guid>" \
  --scope "api://<adapter-application-guid>/Agent.Invoke"
```

The calling app must have the `http://localhost` **Mobile and desktop**
redirect URI and delegated permission/consent for the adapter scope. Select your
organizational user account; do not use a service account password or
client-credentials token. Tokens are held in memory only and never printed or
saved. `--login` takes precedence over `A2A_BEARER_TOKEN`.
The equivalent environment settings are `A2A_TENANT_ID`, `A2A_CLIENT_ID` and
`A2A_SCOPE`. See [authentication](docs/authentication.md#local-testing-with-the-existing-registration)
for the explicitly approved existing-registration local test.

With a token already supplied in the environment, no MSAL dependency is needed:

```sh
python3 -m samples.a2a_client --url http://localhost:5173
```

The dependency-free client discovers the card, sends A2A 1.0 requests, and
reuses the returned context for follow-up turns. Each new turn gets a new
`messageId`. A one-shot invocation is also available:

```sh
python3 -m samples.a2a_client --message "Describe the requests you support."
```

See [CopilotStudioA2A.http](CopilotStudioA2A.http) for exact HTTP examples.

Do not resend an accepted request automatically after timeout, disconnect or
transport failure. The agent may already have taken action. Failed/uncertain
contexts are invalidated; interrupted in-flight contexts are removed at restart.
Completed idle contexts survive restart until expiry. Duplicate receipts survive
restart, but are not an exactly-once execution guarantee or an indefinite history.

### Adaptive Cards and connection consent

With `CopilotStudio:RenderAdaptiveCardText=true`, Adaptive Card 1.x responses
containing visible `TextBlock` elements, optionally nested inside `Container`,
`ColumnSet` and `Column`, become ordinary A2A text in card order. Hidden text is
excluded and the same output-size limit applies. The setting defaults to false
in code; the provided agent configuration explicitly enables it.

This is not an interactive card renderer. Actions (including `Action.OpenUrlDialog`
and `Action.Submit`), inputs, authentication and refresh require an interactive
client and fail explicitly. Images, other unsupported elements, conditional
fallbacks and empty cards also fail rather than losing content. The bridge never
clicks links, approves connections or submits card actions on the user's behalf.

The configured Jira/Confluence agent was observed returning an interactive
connection card after a successful delegated SDK message turn. Complete its
connection/consent interaction in a supported client as the same organizational user, then
recheck the A2A path. OBO permission alone does not complete this interaction.

## Verification

```sh
dotnet build copilot-studio-a2a.sln --no-restore -warnaserror
dotnet test tests/CopilotStudioA2A.Tests/CopilotStudioA2A.Tests.csproj --no-build --no-restore
python3 -m unittest samples.test_clients samples.test_user_login
dotnet list CopilotStudioA2A.csproj package --vulnerable --include-transitive --no-restore
```

The .NET suite uses real ASP.NET authentication with locally signed test tokens,
real A2A SDK client/server serialization, temporary SQLite databases, and the
official Copilot SDK against a mocked HTTP/SSE endpoint. No tenant credentials,
sign-in, model calls or cloud resources are required.
The optional sign-in unit checks also run offline without MSAL installed.

Optional SDK imports and client construction are checked in a separate CI job
with networking blocked during the tests. After installing both optional sample
requirements in a private Python 3.11+ environment, run
`python3 -m unittest samples.test_optional_clients`.

Against an already-running configured service:

```sh
python3 -m samples.test_server --url http://localhost:5173
```

This checks discovery, health and unauthenticated rejection only. An explicit
`--message` opts into an actual agent invocation and can consume credits or
perform actions. Live OBO consent and agent-specific SSO must be validated by
the operator before production rollout.

## Deployment and observability

For container packaging, image verification and ACR publication, follow the
[ACR deployment runbook](deployment.md). It includes a non-root .NET image,
runtime settings example and manual GitHub OIDC publication workflow.
**ACR publication is not runtime deployment.** Container Apps production hosting
remains blocked until an external durable state store replaces local SQLite;
no database or Container Apps deployment is introduced by the packaging.

```sh
dotnet publish CopilotStudioA2A.csproj -c Release --no-restore -o ./publish
```

Deploy one instance on a supported .NET 10 host with HTTPS ingress and a private
persistent **local** volume for SQLite. Do not place the database on a network
share, inside a read-only image, or in a source-sync directory. Unix directories
must be mode `0700`; on Windows configure a service-account-only ACL. A second
process using the same state directory fails startup. Independent replicas with
different directories are not a supported scale-out configuration.

Keep credentials outside the publish directory. SQLite contains context IDs,
backend conversation IDs, hashed caller IDs, target hashes, receipt IDs and
expiry/busy state, not access tokens or transcripts. Protect storage and backups;
hashing identifiers is not encryption. Back up/restore the database only with the
service stopped, and account for the WAL files.

Structured logs omit prompts, responses, bearer tokens and raw upstream errors.
OBO failures include an allowlisted OAuth error code and Entra correlation ID
to distinguish bridge credentials, consent and scope problems without exposing
the provider response. Use that correlation ID in Entra sign-in diagnostics.
The `CopilotStudioA2A` diagnostic source emits invocation activities, the
`a2a.invocations` counter and `a2a.duration` histogram tagged by outcome.
An approved .NET diagnostics/OpenTelemetry collector can subscribe; no telemetry
export destination is configured automatically.

## Migration from 1.x

This is an intentional breaking migration to the approved SDK-only contract.

| Old surface | Replacement |
| --- | --- |
| Direct Line and `ConnectionMode` | Official Copilot Studio client only |
| Optional `EnableAuthPassthrough` | Mandatory delegated authentication and scope enforcement |
| `Cloud` / custom `DirectConnectUrl` | Commercial cloud SDK discovery from environment/schema |
| `/v1/card` and A2A 0.3 | Well-known A2A 1.0 card and updated consumers |
| `message/send`, `kind`, `role: user` | `SendMessage`, presence-based parts, `role: ROLE_USER` |
| `result.parts` | `result.message.parts` |
| `/health` | `/health/live` and `/health/ready` |
| Stateless per-request conversations | Caller-bound SQLite conversation mapping |
| Google-folder direct client | Dependency-free `python3 -m samples.a2a_client` |
| Foundry `A2APreviewTool` | `A2ATool` with an A2A 1.0 OAuth identity-passthrough connection |

Remove obsolete settings from user secrets and deployment configuration. Do not
upgrade consumers separately from the endpoint contract. Start with a reviewed
sandbox agent, test two turns and its authentication pattern, then switch consumers.

## Further documentation and samples

- [Architecture and failure semantics](docs/architecture.md)
- [Delegated authentication and optional bot SSO](docs/authentication.md)
- [ACR packaging and publication](deployment.md)
- [Foundry portal](samples/azure_foundry_portal/README.md)
- [Foundry Python SDK](samples/azure_foundry_sdk/README.md)
- [Optional Google ADK client](samples/google_adk_client/README.md)
- [Roadmap and explicit boundaries](TODO.md)
- [Contributing](CONTRIBUTING.md), [support](SUPPORT.md), [security reporting](SECURITY.md)

## References

- [Microsoft: standard-harness SDK integration](https://learn.microsoft.com/microsoft-copilot-studio/publication-integrate-web-or-native-app-m365-agents-sdk)
- [Official Copilot Studio client sample](https://github.com/microsoft/Agents/tree/main/samples/dotnet/copilotstudio-client)
- [A2A 1.0 specification](https://a2a-protocol.org/latest/specification/)
- [Standalone A2A .NET SDK](https://github.com/a2aproject/a2a-dotnet)
- [Foundry A2A protocol support](https://learn.microsoft.com/azure/foundry/agents/how-to/tools/agent-to-agent)

## License and trademarks

Licensed under the [MIT License](LICENSE). Contributions follow the
[Code of Conduct](CODE_OF_CONDUCT.md). Microsoft and third-party trademarks
remain subject to their owners' policies; this adapter does not imply vendor
certification or sponsorship.
