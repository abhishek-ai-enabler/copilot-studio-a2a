# Standard Harness adapter architecture

## Design

The service translates a synchronous A2A 1.0 text request into a published
Copilot Studio Standard Harness conversation. It does not host a model or
an orchestration framework.

```mermaid
flowchart LR
    Client[A2A 1.0 client] --> Auth[Entra JWT and delegated scope validation]
    Auth --> Limits[Concurrency, rate and body limits]
    Limits --> Handler[A2A request handler]
    Handler --> Store[Local SQLite context and receipt store]
    Handler --> SDK[Official Copilot Studio SDK]
    SDK --> OBO[MSAL delegated OBO]
    SDK --> Agent[Published Standard Harness agent]
```

| Component | Responsibility |
| --- | --- |
| [Program](../Program.cs) | DI, authentication/authorization, HTTP bounds, discovery, invocation, health |
| [Bridge settings](../Services/BridgeSettings.cs) | Validated single-agent commercial-cloud configuration |
| [Agent card factory](../Services/AgentCardFactory.cs) | A2A 1.0 interfaces, reviewed skills and matching OAuth requirements |
| [Request handler](../Services/BridgeRequestHandler.cs) | Text contract, invocation deadline, state lifecycle, safe errors and diagnostics |
| [Conversation store](../Services/ConversationStore.cs) | Caller/target isolation, restart-safe mapping, duplicate detection and capacity |
| [Copilot conversation](../Services/CopilotConversation.cs) | Startup, reply aggregation, optional SSO, content/activity bounds |
| [Copilot transport](../Services/CopilotTransport.cs) | Request-bound SDK client, MSAL OBO, bounded HTTP responses |
| [Adaptive Card text](../Services/AdaptiveCardText.cs) | Opt-in bounded presentation-only text extraction; refuses actions, consent, inputs and unsupported content |

The A2A SDK supplies wire models, parsing and serialization. The service implements
its `IA2ARequestHandler` contract directly: one message operation is supported and
unsupported operations return explicit protocol errors. This avoids installing
an unused background task/push-notification pipeline.

## Invocation sequence

1. Validate token signature, issuer, audience and lifetime. Require tenant, user
   object ID and the configured delegated scope.
2. Apply global concurrency and per-user limits; reject excess work before dispatch.
3. Bound and parse the request with the A2A SDK. Reject unsupported modalities,
   tasks, extensions, push configuration and incompatible output modes.
4. Begin one deadline spanning all downstream invocation work.
5. In a short SQLite transaction, validate the caller-owned context or create one,
   reject duplicate accepted message IDs, and mark the context busy.
6. Create a request-bound SDK client. Its token callback acquires a delegated token
   via MSAL OBO; no token provider is shared across callers.
7. For a new context, consume startup activities, validate/persist the backend
   conversation ID and process an approved SSO challenge if present. Do not return
   a greeting as the answer.
8. Execute the user message exactly once. Aggregate all supported answer messages.
   A confirmed exchange during execution can supply the post-auth answer.
9. Mark the context idle and return `result.message` with the same context ID.
10. On failure, invalidate the context and retain the accepted-message receipt.
    Never replay the user message or send an empty-message continuation probe.

## State and concurrency

SQLite schema version 1 has two tables:

| Table | Stored fields | Purpose |
| --- | --- | --- |
| `conversations` | Context ID, caller hash, target hash, backend conversation ID, expiry, busy state | Multi-turn mapping and ownership |
| `receipts` | Caller hash, target hash, accepted message ID, expiry | Bounded duplicate-submission protection |

The caller hash includes tenant and user object ID. The target hash includes
tenant/application, environment and agent schema. A client cannot select a raw
Copilot conversation ID or reuse another caller's context.

An exclusive file lock enforces one process per state directory. Short database
operations are serialized; network calls do not hold a SQLite transaction.
Concurrent turns on the same context are rejected explicitly rather than queued.
Different contexts can execute concurrently up to the configured global limit.

Completed contexts survive restart. Busy contexts are removed on restart because
their last execution outcome is uncertain. Receipts remain until expiry. After
receipt expiry there is no indefinite deduplication guarantee: clients must never
automatically replay uncertain agent work.

The database must be on private local persistent storage. Replicas with separate
databases, shared network filesystems and automatic horizontal scaling are not
supported by this lightweight deployment contract.

## Failure semantics

| Condition | Behaviour |
| --- | --- |
| Missing/invalid access token | HTTP 401 |
| Valid token without required tenant/user/scope | HTTP 403 |
| In-flight or per-user HTTP capacity exceeded | HTTP 429; request not dispatched |
| Oversized HTTP body / slow body upload | HTTP 413 / 408 |
| Invalid text or inaccessible/expired context | JSON-RPC invalid-params error |
| Duplicate message or busy context | JSON-RPC invalid-request error |
| Unsupported modality, task or push operation | Appropriate A2A unsupported error |
| Upstream failure / deadline | Sanitized JSON-RPC error, not `result.message` |
| Missing, oversized or unsupported agent response | A2A invalid-agent-response error |
| Unconfirmed/denied SSO | Explicit authentication-related A2A error; no retry |
| Caller disconnect | Cancellation propagated through SDK/token/state calls |
| Unavailable SQLite at startup | Startup fails; never serves false readiness |

When backend execution may already have happened, the error states that the
invocation must not be replayed automatically. No atomic transaction spans
Copilot Studio and SQLite; this is not an exactly-once execution system.

## Content and telemetry

The service is deliberately text-only and non-streaming. The SDK still consumes
SSE, but each upstream payload is bounded before parsing. With
`CopilotStudio:RenderAdaptiveCardText` enabled, visible `TextBlock` content in
presentation-only Adaptive Card 1.x containers/columns is converted into plain
text under the existing output limit. Other rich content is rejected explicitly.
Actions, inputs, authentication and refresh are checked before extracting any
card text, so a connection/consent prompt is never mistaken for a completed
answer. OAuth cards remain separate and use only the approved SSO path.

Logs include safe failure categories, upstream operation, HTTP status, provider
error codes and service request IDs, not prompts, tokens, raw
provider exceptions or response bodies. Diagnostics use `CopilotStudioA2A` with
invocation count and latency by outcome. A deployment can attach an approved
collector; this repository does not send telemetry to an external destination.

No latency or memory improvement percentage is claimed. Compare adapter-only
latency, upstream request count and resident memory under equivalent workloads
before making performance claims. The SDK can perform endpoint discovery in
addition to conversation execution; count those requests in measurements.

## Verification boundaries

The offline suite covers real A2A serialization, JWT policies, isolated persistent
contexts, expiry, duplicate protection, limits, SSO responses, cancellation and the
official Copilot SDK's discovery/SSE contract using mocked HTTP.

Tenant consent, licensing, published-agent access, actual SSO provider behaviour
and client-specific OAuth UX remain operator-run acceptance checks. See
[authentication](authentication.md) and [README](../README.md).
