# ACR packaging and publication runbook

## Scope and deployment gate

This runbook prepares the Standard Harness A2A adapter as a Linux container and
publishes it to **Azure Container Registry (ACR)**. Publication is not application
deployment: ACR does not run the image or expose an agent card.

The sibling AI workflow project's deployment runbook informed the sequence:
verify source, build explicitly for `linux/amd64`, validate the image, authenticate
without registry admin passwords, publish a unique tag, and record the digest.
Its deployed resource names, subscription, port, API-key authentication and
Container Apps configuration are **not** this application's configuration.

### Selected Azure Landing Zone target

The operator selected a separate existing registry, not the sibling application's
registry. These values were checked using read-only Azure CLI queries on
2026-10-21:

| Setting | Selected / observed value |
| --- | --- |
| Subscription | `<subscription-name>` |
| Subscription ID | `<subscription-guid>` |
| Tenant ID | `<tenant-guid>` |
| Resource group | `<resource-group>` |
| Region / SKU | `swedencentral` / Premium |
| ACR resource name | `<registry>` (spelling verified against Azure) |
| Login server | `<registry>.azurecr.io` |
| Image repository | `copilot-studio-a2a` |
| Public network access | Disabled; must remain disabled |
| Registry admin user | Disabled; must remain disabled |
| Permission mode | `LegacyRegistryPermissions` (classic registry RBAC) |
| Private endpoint connections | Approved: `<acr-private-endpoint>` |
| DNS from the current workstation | Resolves privately to `<private-ip-2>` |
| Registry HTTPS reachability | `/v2/` returns the expected unauthenticated HTTP `401` |
| Regional image-data endpoint | `<registry>.swedencentral.data.azurecr.io`, privately resolved to `<private-ip-1>` |
| Source publication decision | Operator authorized committing the intended changes after validation, then publishing that commit; no working-tree snapshot publication |

**Private connectivity and authenticated image publication are verified** by the
release recorded below. For future releases, source validation, a clean commit,
private connectivity and push authorization remain release gates.
Do not enable public access, registry admin credentials, or firewall exceptions
as a workaround.

Preserve the existing private endpoint, approved VNet/subnet and centrally managed
private DNS. The publishing workstation or runner must use that private path.
Do not create a replacement VNet or a manually managed private DNS zone. Verify
both registry and regional image-data endpoint connectivity from the machine
that will perform the push. Confirm registry-scoped push authorization separately.

Follow the sibling project's **process**, not its historical workarounds:
approved identity -> private connectivity -> clean committed source -> AMD64
build -> offline image validation -> unique image tag -> push -> digest/platform
verification. No registry configuration, role assignments, networking, or running
Container Apps settings were changed; publication added only the new application
image.

### Successful ACR publication: 2026-10-21

The image was built from a clean committed tree, tested locally, and pushed from
the workstation through the registry's private endpoint. The tag was read back
from ACR, and the remote OCI index was inspected to verify its runnable platform.

| Release evidence | Value |
| --- | --- |
| Image source commit | `efb31976e942d62eb9069856e3cd994d1e3f2ac1` |
| Image tag | `sha-efb31976e942d62eb9069856e3cd994d1e3f2ac1-20261021065452` |
| ACR creation time (UTC) | `2026-10-21T06:56:36.216698Z` |
| OCI index digest | `sha256:5b1057e4fd57e8da34b0f96dec55d90ee93aa4a4e8134fa36102981e60820e01` |
| Runnable platform | `linux/amd64` |
| Runnable manifest digest | `sha256:942088d129a593326c63631f1291c3c50beab2fa44e5c367c3bfe1afef24f3fb` |
| Source checks | Build: zero warnings/errors; 53 .NET tests and 4 dependency-free Python tests passed |
| Dependency audit | No vulnerable application/test NuGet packages reported by the configured source |
| Packaging checks | BuildKit checks and both workflow lint checks passed |
| Actual-image checks | Non-root UID, health, both card routes, HTTP 401 enforcement, private SQLite permissions and state-volume persistence across container replacement passed |
| Authentication | Current Azure CLI identity; temporary isolated Docker credential directory, removed after publication |
| GitHub / runtime deployment | Not performed; GitHub private runner setup and runtime hosting remain separate |

Pinned image reference:

```text
<registry>.azurecr.io/copilot-studio-a2a@sha256:5b1057e4fd57e8da34b0f96dec55d90ee93aa4a4e8134fa36102981e60820e01
```

The OCI index also contains a BuildKit attestation manifest marked
`unknown/unknown`; it is provenance metadata, not an additional runnable image.
The source commit above identifies the actual image contents; this publication
record was added afterward as a documentation-only change. No `latest` tag was
published. No live agent invocation or tenant OBO/SSO acceptance was performed.

### Updated delegated-auth image: 2026-10-21 13:40 UTC

The updated image was built from clean committed source and pushed through the
same private registry path. Remote digest and runnable platform were verified.

| Release evidence | Value |
| --- | --- |
| Image source commit | `a70e5befa2032837e71c54fbc10bcc2711f5f2d0` |
| Image tag | `sha-a70e5befa2032837e71c54fbc10bcc2711f5f2d0-20261021133907` |
| ACR creation time (UTC) | `2026-10-21T13:40:23.1799495Z` |
| OCI index digest | `sha256:32aa4b4d39e37ffd3763e052a0168b2538bbae2af2a855b45e777da81c5d59d8` |
| Runnable platform | `linux/amd64` |
| Runnable manifest digest | `sha256:452832428a70eed511045e6ff1117d9bf1fc9806b780900bf27811d75732744d` |
| Source verification | Zero-warning build, 90 .NET tests and 8 Python tests passed; no NuGet vulnerabilities reported |
| Image verification | Docker build checks and actual-image smoke checks passed; updated public `AgentUrl` verified inside the image; no baked-in client secret |
| Scope | ACR publication only; no GitHub source push, running Container App update, credential/grant changes or network-policy changes |

Pinned image reference:

```text
<registry>.azurecr.io/copilot-studio-a2a@sha256:32aa4b4d39e37ffd3763e052a0168b2538bbae2af2a855b45e777da81c5d59d8
```

This publication includes the delegated sign-in diagnostics, bounded
presentation-card support and configured hosted A2A URL. It does not resolve the
confirmed Copilot Studio IP-firewall block or certify live agent invocation.
The separate interactive connection-card requirement may also remain. Temporary
registry credentials were removed after publication. This release record was
added after the image source commit; it is not a different runtime image.

**Current agreed scope: ACR packaging only; no new database.** This application
still requires one process and a private persistent **local** SQLite filesystem.
Azure Container Apps ephemeral storage loses mappings and duplicate-message
receipts when a replica is replaced. An Azure Files/network-share mount is not
a supported workaround. `minReplicas=1`, single-revision mode and a Docker volume
declaration do not solve durable storage or guarantee non-overlapping rollouts.
Do not deploy this version to Container Apps as a production service. First
approve and implement an external transactional state store, with migration and
failure/restart tests. No Container Apps deployment template is included.

| Stage | Delivered here | Operator work remaining |
| --- | --- | --- |
| Package | Multi-stage .NET 10 image, non-root UID `1654`, port `8080`, readiness healthcheck | Review metadata and current image servicing/security findings |
| Verify | Network-isolated image checks; existing code tests | Run the commands below or CI |
| Publish | Manual GitHub OIDC workflow and local commands | Supply an approved ACR and authorized identity/network path |
| Run | Runtime settings example and supported local-volume guidance | Choose a supported host, or replace SQLite before Container Apps |
| Live acceptance | Public discovery and authenticated invocation contract | Verify real delegated OBO and agent-specific SSO with operator approval |

## 1. Files and configuration

Run commands from this repository root.

| File | Purpose / changes required |
| --- | --- |
| [Dockerfile](Dockerfile) | Locked restore and Release publish; ASP.NET runtime only; no SDK/source in final image |
| [.dockerignore](.dockerignore) | Allowlist of runtime sources and manifests; credentials, certificates, databases, samples and Git history stay outside the build context |
| [appsettings.json](appsettings.json) | Review public agent name, description, version and skills before building; leave secrets out |
| [deploy/runtime.env.example](deploy/runtime.env.example) | Copy to ignored `deploy/runtime.env`; replace every `REPLACE_WITH_...` value for the eventual runtime |
| [scripts/smoke_container.py](scripts/smoke_container.py) | Repeatable actual-image checks with fake credentials and no external networking |
| [.github/workflows/verify.yml](.github/workflows/verify.yml) | Code checks plus container build and smoke checks on pushes/PRs |
| [.github/workflows/publish-acr.yml](.github/workflows/publish-acr.yml) | Manual verified image publication; does not deploy a runtime |

The Dockerfile uses official .NET 10 Ubuntu Noble images so the runtime's `curl`
probe and SQLite native library have a conventional glibc environment. Base tags
are serviced, not immutable; publication uses `--pull`. Review/scan each release
using approved tooling, rebuild for servicing updates, and deploy the resulting
application image **by digest**. No private source is sent to an online scanner.

The image contains the reviewed non-secret configuration file. All target IDs,
public URLs and credentials can be supplied at runtime. `appsettings.Development.json`
is deliberately excluded. A `.env` file is not read automatically by .NET:
Docker needs an explicit `--env-file` argument.

## 2. Prerequisites

- Docker Engine/Desktop with Buildx and Linux container support.
- .NET 10 SDK and Python 3.9+ for local source checks.
- Azure CLI and permission to push to an approved existing registry.
- A runner/workstation that can resolve and reach that registry. Private ACR
  requires its approved private-network path/DNS; GitHub-hosted runners do not
  automatically have that access.
- For live hosting later: a published Standard Harness agent, completed Entra
  API registration/consent, a delegated-user caller and a supported state store.

Use the selected target above, not the sibling application's registry. Check
the account and target explicitly before publishing.
Keep registry admin credentials disabled.

## 3. Verify the source

```bash
dotnet restore copilot-studio-a2a.sln --locked-mode
dotnet build copilot-studio-a2a.sln --no-restore -warnaserror
dotnet test tests/CopilotStudioA2A.Tests/CopilotStudioA2A.Tests.csproj --no-build --no-restore
python3 -m unittest samples.test_clients
dotnet list copilot-studio-a2a.sln package --vulnerable --include-transitive --no-restore
```

The publication workflow also fails if the machine-readable vulnerability report
contains findings. Review newly reported findings rather than bypassing the gate.
Commit all intended source/container changes before a release; a commit tag must
not pretend to identify uncommitted content.

## 4. Build and verify the actual container

```bash
docker buildx build --check --platform linux/amd64 .
docker buildx build --platform linux/amd64 --pull --load \
  --tag copilot-studio-a2a:local .
python3 scripts/smoke_container.py --image copilot-studio-a2a:local
docker image inspect copilot-studio-a2a:local \
  --format '{{.Os}}/{{.Architecture}} user={{.Config.User}}'
```

Expected platform/user: `linux/amd64 user=1654`. Explicit platform selection
avoids publishing an accidental Apple Silicon-only image. Local Docker needs
AMD64 emulation on an ARM64 workstation; GitHub's Ubuntu runner is native AMD64.

The smoke script creates uniquely named temporary Docker resources and removes
them on completion. It checks:

- Production startup on a read-only root filesystem, with a writable local volume.
- Health and both A2A card discovery routes, including the configured HTTPS interface.
- HTTP `401` for unauthenticated invocation.
- UID `1654`, state directory mode `0700`, actual SQLite creation, and no SDK/source.
- Readiness and volume data after destroying and replacing the container.

It uses `--network none` and fake configuration. It does not call Copilot Studio,
obtain tokens, consume credits, or certify real Entra/agent access. A readiness
response is not proof of live invocation. These volume checks are not evidence
that SQLite works on Azure Files or that conversation continuity scales out.

## 5. Publish manually from an authorized workstation

These commands push an image but do not create Azure resources. They target the
registry selected above. Run only after its private connectivity is ready and
the operator has committed the intended changes. Run in Bash and stop on any failed command.
Authenticate using the organization's approved interactive or workload-federated
Azure CLI login; never put an SPN secret on a command line.

```bash
set -euo pipefail
SUBSCRIPTION_ID="<subscription-guid>"
ACR_NAME="<registry>"
REPOSITORY="copilot-studio-a2a"

# Check the source before acquiring registry credentials.
test -z "$(git status --porcelain)"
az login
az account set --subscription "$SUBSCRIPTION_ID"
az account show --query '{subscription:id,tenant:tenantId,name:name}' -o table
REGISTRY=$(az acr show --name "$ACR_NAME" --query loginServer -o tsv)
az acr login --name "$ACR_NAME"

# Recheck after authentication in case files changed in the meantime.
test -z "$(git status --porcelain)"
TAG="sha-$(git rev-parse HEAD)-$(date -u +%Y%m%d%H%M%S)"
IMAGE="$REGISTRY/$REPOSITORY:$TAG"
docker buildx build --platform linux/amd64 --pull --load --tag "$IMAGE" .
python3 scripts/smoke_container.py --image "$IMAGE"
docker push "$IMAGE"

# Record both the readable tag and the immutable registry reference.
printf 'Tag: %s\n' "$IMAGE"
docker image inspect "$IMAGE" --format '{{index .RepoDigests 0}}'
az acr repository show --name "$ACR_NAME" --image "$REPOSITORY:$TAG" \
  --query '{digest:digest,name:name}' -o json
docker logout "$REGISTRY"
```

Use the actual `loginServer` returned by Azure: it can include a generated DNS
suffix and is not always simply `<registry-name>.azurecr.io`. No `latest` tag is
published. Unique tags improve traceability, but tags can still be overwritten
by authorized users; retain and use the `repository@sha256:...` reference.
Apply organizational retention/tag-lock policies separately.

If a command fails after registry login, run `docker logout "$REGISTRY"` when
finished troubleshooting. Retain the previous approved digest for rollback;
do not delete other applications' registry content.

## 6. Publish with GitHub Actions and OIDC

1. Push the reviewed changes to the repository. No workflow runs from local,
   uncommitted files.
2. Create the GitHub environment **`acr-publish`**. Configure required reviewers
   and restrict eligible deployment branches/tags.
3. Configure an Entra workload-federated credential for the publication identity:
   issuer `https://token.actions.githubusercontent.com`, audience
   `api://AzureADTokenExchange`, subject
   `repo:<owner>/<repository>:environment:acr-publish`.
   Enterprise GitHub installations must use their own supported OIDC issuer.
4. Grant only necessary registry permissions. For classic registry RBAC use
   `AcrPush` scoped to this registry. For an ABAC-enabled registry use
   `Container Registry Repository Writer` with a condition for this repository;
   also provide registry read access needed by `az acr show`. Ask the registry
   owner to select assignments for its configured permission mode.
5. Define these **environment variables** (not application credentials):

   | GitHub variable | Example / purpose |
   | --- | --- |
   | `AZURE_CLIENT_ID` | Build identity application/client GUID |
   | `AZURE_TENANT_ID` | `<tenant-guid>` |
   | `AZURE_SUBSCRIPTION_ID` | `<subscription-guid>` |
   | `ACR_NAME` | `<registry>` |
   | `ACR_REPOSITORY` | `copilot-studio-a2a` |

6. This selected registry is private. Replace `runs-on: ubuntu-latest` on the
   publication job with the approved network-connected runner labels before
   running it. Do not guess a runner label or use a public endpoint to make a
   GitHub-hosted runner work. Check source/package download egress as well as
   registry access. The private endpoint is approved and workstation registry
   access is verified; exact runner labels remain unconfigured. The workflow
   has not been dispatched; workstation publication does not configure GitHub.
7. Run **Publish verified image to ACR** from Actions on an approved ref.
8. Approve the environment gate. The workflow reruns source verification and
   dependency auditing, builds AMD64, smoke-tests that image, then logs into
   Azure and pushes that same image.
9. Save the tag and pinned digest from the workflow summary. This workflow does
   not change a Container App, ingress, secrets, or a running revision.

Publication uses OIDC, not an Azure client secret or ACR admin password. Its
identity is independent of the adapter's OBO identity. The eventual runtime
should also use a separate least-privilege image-pull identity (`AcrPull` in
classic RBAC, or the appropriate repository-reader role in ABAC mode).

## 7. Runtime settings for a supported host

This section is preparation, **not** approval to run the current SQLite design
on Container Apps.

```bash
cp deploy/runtime.env.example deploy/runtime.env
chmod 600 deploy/runtime.env
```

Replace every placeholder; review [authentication](docs/authentication.md).
The final HTTPS URL belongs to the application ingress, **not ACR**.

| Runtime setting | Where its value comes from |
| --- | --- |
| `CopilotStudio__EnvironmentId` / `SchemaName` | Published Standard Harness agent settings |
| `CopilotStudio__AzureAd__TenantId` / `ClientId` | Adapter API registration, not the ACR publishing identity |
| `CopilotStudio__AzureAd__Audience` | Adapter Application ID URI, normally `api://<adapter-client-guid>` |
| `CopilotStudio__AzureAd__RequiredScope` | Exposed delegated scope; default `Agent.Invoke` |
| `A2A__AgentUrl` | `https://<application-host>/a2a/copilot-studio` |
| `A2A__AgentName`, description, version, skills | Reviewed public metadata; may override the image configuration |
| `State__Directory` | Private persistent local directory, default container path `/var/lib/copilot-studio-a2a/state` |
| `CopilotStudio__SsoConnectionName` | Optional approved bot-level SSO connection |

Supply exactly one OBO credential through a protected runtime mechanism:
`CopilotStudio__AzureAd__ClientSecret`, **or** a privately mounted PFX referenced
by `CopilotStudio__AzureAd__CertificatePath` and optional `CertificatePassword`.
Never bake credentials/certificates into image layers, build arguments, Git,
workflow logs, or public configuration. Docker environment variables are visible
to Docker administrators; treat daemon/host access as privileged.

For a single Linux Docker host with durable local disk, use a named volume:

```bash
docker volume create copilot-studio-a2a-state
# Supply reviewed non-secret runtime.env and inject the credential securely.
# This example passes an already-exported secret by name, not its literal value.
docker run -d --name copilot-studio-a2a --restart unless-stopped \
  --read-only --tmpfs /tmp:rw,noexec,nosuid,size=64m \
  --publish 127.0.0.1:8080:8080 \
  --mount type=volume,src=copilot-studio-a2a-state,dst=/var/lib/copilot-studio-a2a \
  --env-file deploy/runtime.env \
  --env CopilotStudio__AzureAd__ClientSecret \
  "<registry>/<repository>@sha256:<approved-digest>"
```

Mount the **parent** path as shown: a new empty Docker volume receives the image's
private `state` subdirectory with the correct ownership. A pre-existing volume or
bind mount must be prepared for UID/GID `1654:1654`, mode `0700` on the state
subdirectory. Do not override the container user with root to work around errors.
Use HTTPS ingress in front of the loopback listener; keep one instance, stop the
old instance before starting its replacement, and preserve the same volume.
Do not run `docker volume rm` against production state.

If you restrict `AllowedHosts`, allow the health probe's Host header as well as
the approved ingress hostname; the built-in Docker probe uses `localhost`.
Allow public discovery/health through ingress-level authentication rules while
preserving delegated authentication on invocation.

## 8. Discovery, acceptance and rollback

Once a supported runtime is live:

| URL / check | Expected result |
| --- | --- |
| `/health/live` | HTTP 200, `status=live` |
| `/health/ready` | HTTP 200, `status=ready`, `state=single-instance-sqlite` |
| `/.well-known/agent-card.json` | Public A2A 1.0 card with the final HTTPS invocation URL |
| `/a2a/copilot-studio/.well-known/agent-card.json` | Same card |
| `POST /a2a/copilot-studio` without a token | HTTP 401 |

```bash
python3 -m samples.test_server --url https://<application-host>
```

The card is generated at startup; no separate card upload is needed. Restart
after card configuration changes. Live delegated invocation requires a user
access token for the adapter API; a build SPN or app-only token is not sufficient.
Only with operator approval, test a real first turn and follow-up, consent,
licensing, SSO, timeout/failure behaviour and continuity after a controlled restart.

Before a release, record its commit, digest, configuration version and verification
evidence. Back up SQLite only with the service stopped, including its WAL files.
Roll back by stopping the new process and running the previous approved image
digest against compatible configuration/state. Do not assume a previous image
understands a newer schema; check the database version and restore a compatible
backup if needed. Never roll back by deleting state or replaying uncertain turns.

## References

- [ACR authentication](https://learn.microsoft.com/azure/container-registry/container-registry-authentication)
- [ACR roles and permissions](https://learn.microsoft.com/azure/container-registry/container-registry-rbac-built-in-roles-overview)
- [Azure Login with GitHub OIDC](https://learn.microsoft.com/azure/developer/github/connect-from-azure-openid-connect)
- [Container Apps storage mounts](https://learn.microsoft.com/azure/container-apps/storage-mounts)
- [.NET container images](https://learn.microsoft.com/dotnet/core/docker/container-images)
- [Standard Harness SDK integration](https://learn.microsoft.com/microsoft-copilot-studio/publication-integrate-web-or-native-app-m365-agents-sdk)
