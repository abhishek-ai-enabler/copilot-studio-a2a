# Standard Harness adapter scope

## Implemented

- [x] SDK-only invocation of published Standard Harness agents.
- [x] A2A 1.0 JSON-RPC and standard discovery with reviewed skills and OAuth metadata.
- [x] Mandatory delegated Entra authentication, scope/tenant checks and OBO.
- [x] Optional explicitly approved bot-level SSO with confirmed exchange handling.
- [x] SQLite conversation persistence, caller/target isolation, expiry and exclusive instance ownership.
- [x] Bounded duplicate-message receipts and invalidation of uncertain contexts.
- [x] Complete text replies, protocol errors, cancellation and end-to-end invocation timeout.
- [x] HTTP/content/activity bounds, concurrency limits and per-user rate limits.
- [x] Liveness/readiness, safe structured logs and .NET diagnostic instruments.
- [x] Offline protocol, real-SDK contract, state, authentication and sample-client tests.
- [x] Pinned NuGet dependencies/lockfiles, CI checks and updated consumer examples.

## Operator acceptance before rollout

- [ ] Configure reviewed agent metadata and skills for the actual published agent.
- [ ] Validate live delegated invocation, consent/licensing and two-turn continuity.
- [ ] Validate real agent-level SSO if the chosen agent requires it.
- [ ] Validate the selected external client's OAuth UX and A2A 1.0 interoperability.
- [ ] Provision a private local persistent volume and a single instance.
- [ ] Attach approved telemetry collection and verify operational alerting.
- [ ] Measure representative latency/memory/capacity before making efficiency claims.

## Deliberately out of scope

No Direct Line, A2A 0.3 compatibility, app-only SDK invocation, automatic retries,
horizontal scaling, sovereign clouds, background tasks, push notifications,
streaming A2A responses or rich attachment translation. No AKS/Helm stack,
dynamic agent database, extra model, or automatic topic-to-skill export is needed
for the accepted lightweight single-instance contract.

Adding any of these requires a new supported contract and corresponding
interoperability/identity tests, not just a capability flag in the card.
