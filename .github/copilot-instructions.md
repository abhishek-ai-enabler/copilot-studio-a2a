# Copilot Studio Standard Harness adapter

This project exposes published **Standard Harness** agents over A2A 1.0 JSON-RPC.
Keep it a small .NET 10 adapter using the standalone A2A SDK and official Copilot
Studio client. Do not reintroduce Direct Line, a generic model/orchestration
framework, A2A 0.3 compatibility or anonymous/app-only invocation.

See [architecture](../docs/architecture.md), [authentication](../docs/authentication.md)
and the [README](../README.md) for the current contract.

- Preserve delegated caller identity and scope enforcement.
- Bind persistent contexts to caller and target; never infer ownership from context ID alone.
- Use one private local SQLite directory and one process. No silent multi-replica assumptions.
- Never turn backend failures into successful agent text or automatically replay uncertain work.
- Advertise only implemented capabilities. Keep skills curated and authentication metadata aligned.
- Never log or persist tokens, prompts, responses or raw provider errors.
- Keep package versions pinned and update lockfiles when dependencies change.
- Follow nullable/file-scoped C# conventions and keep parsing at protocol boundaries.

## Local verification

```sh
dotnet restore copilot-studio-a2a.sln --locked-mode
dotnet build copilot-studio-a2a.sln --no-restore -warnaserror
dotnet test tests/CopilotStudioA2A.Tests/CopilotStudioA2A.Tests.csproj --no-build --no-restore
python3 -m unittest samples.test_clients
```

These checks are offline with respect to tenants. Real agent invocation needs
explicit operator approval because it can consume credits or perform actions.
