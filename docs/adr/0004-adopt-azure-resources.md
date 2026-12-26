---
status: accepted (17.0)
---

# Typed Azure resources are adopted and provisioned on the emulator

Date: 2026-11-28

The Azure package keeps Aspire's own typed Azure resources (`AddAzureStorage().AddBlobs()` and the rest) as the API, so an AppHost moves to ordinary Azure provisioning unchanged when emulation is disabled. In local runs, prefer directing Aspire's provisioner to the emulator over maintaining a second deployment implementation. The choice must preserve local isolation, the original declarations and the application's SDK calls.

Aspire 17's Azure provisioner has internal, hard-coded ARM options; there is no public way to point it at another endpoint. In the Aspire 17.0.0 Storage experiment, local deployment succeeded but both managed workloads initially remained in `Starting` (X14). Completing the current provisioning task in a public pipeline step let both read back their Blob data (X14b). That result did not establish stock health, `WaitFor` or role enforcement.

The bridge is service-agnostic, like the AWS bridge: it keeps no list of supported services, and the emulator's own coverage decides what works. A deployment the emulator rejects stops the AppHost with the emulator's error. A host suffix helps classify an output, but cannot prove the destination is local. Preserve the logical host and port when the emulator or certificate requires them. Verify where each caller actually connects.

**Reuse before replacement.** Check public extension points first. If those are insufficient, measure a narrow, run-scoped adapter against the adoption fallback under the [workaround rules](../engineering/deviation-protocol.md#a-workaround-at-an-upstream-boundary). Test the upstream contract and its removal condition on upgrades. Redirecting ARM alone is insufficient if identity discovery, health or cached deployment state still uses the wrong environment. No particular adapter is approved by this decision.

**Selecting the path.** Of the paths that meet every requirement here, choose the one that re-implements less upstream behavior. Every non-public seam needs a contract test that fails on an upstream change before any request is sent. Whichever path is chosen, resolve the ARM target before provisioning and stop the AppHost if it is not the selected local emulator: a replaced ARM client that silently stops applying would otherwise send the deployment to real Azure. Keep the run's Azure deployment state in memory. Never read or write the developer's real Azure deployment state, and leave parameter persistence unchanged.

**Fallback.** If reuse cannot meet those requirements or would re-implement more upstream behavior, mark eligible resources with `EmulatorResourceAnnotation` so the native provisioner skips them. Deploy their generated templates locally, validate and map outputs and complete the current provisioning task in a public pipeline step. Do not deploy a resource twice. A failed run must never switch strategies or retry against real Azure.

**Consequences.** Each run deploys the emulated resources again; no deployment state survives the run. Resources already using a per-service emulator keep their own provisioner and endpoints. The AppHost author supplies the typed service packages. Publishing describes real Azure.

## Azure preview

Both Azure backends must pass the [mixed-cloud acceptance scenario](0002-one-package-per-cloud.md#backend-swaps-and-independent-delivery) before preview. That requirement does not delay AWS stable.

## Developer contract

The application keeps its standard client registration, for example `AddAzureBlobServiceClient("blobs")`, in all environments. Only the AppHost selects an emulator. No second client registration, emulator-specific application branch or separate local infrastructure definition is required. The local Azure path must work without a real Azure account, subscription, Azure CLI or developer login. A vendor's activation requirement is separate.

Aspire generates Bicep from the typed resource definition. Its [Azure provisioner](https://github.com/microsoft/aspire/blob/2d325b13709752ba6d9a943635c5e2940a2530c0/src/Aspire.Hosting.Azure/Provisioning/Provisioners/BicepProvisioner.cs#L544-L566) already compiles Bicep into the JSON template accepted by Azure Resource Manager (ARM). The local path reuses that definition and directs deployment to the emulator. The application does not compile or deploy templates.

For deployments that need compilation, prefer the standalone Bicep CLI. It must suffice on its own. An existing Azure CLI with working Bicep support may provide the compiler when the standalone tool is absent. No Azure login or automatic tool installation is required. If neither is available, explain the missing prerequisite before deployment.

Each Azure backend must demonstrate a Storage account, Blob write/read, Queue send/receive, Table insert/read and one non-Storage service with a different output shape. The last service can differ by backend. These are minimum preview checks, not a service allowlist. If the emulator rejects a deployment, end the AppHost run with the resource, backend and sanitized cause and a non-zero exit code, even if an earlier resource succeeded. Outputs that the earlier resource already published stay published; the run still fails and nothing is rolled back locally. Aspire starts Azure provisioning after `StartAsync` returns, so the failure cannot surface from that call. The sanitized cause applies to this package's entry; when Aspire's provisioner runs the deployment, its own log keeps the emulator's error response. Stopping the AppHost during a local deployment ends without an indefinite wait and publishes no outputs, but does not cancel the deployment in the emulator ([Upstream Watch](../upstream-watch.md#live-stopping-the-apphost-does-not-cancel-aspires-in-flight-azure-deployment)). Never silently skip the resource or retry on real Azure.

## Authentication and authorization

The emulator image determines which authentication methods it accepts and which role assignments it enforces. Hosting configures a supported local method for each caller. It does not implement an identity provider, reproduce Azure role enforcement or require both vendors to use the same authentication method.

Hosting owns isolation. Check the provisioner, AppHost health checks and workloads separately. None may attempt public identity discovery or fall back to developer credentials for an emulated resource. If the image offers no usable local path, report the limitation rather than silently weakening the resource's access policy. A local token alone does not establish isolation.

Test allowed and denied operations separately. If an emulator accepts a write under a read-only role, document that limitation for the tested version. Missing role enforcement alone does not block preview. A failed required operation or failed isolation check still does.

## Network and activation

Use dynamically allocated host ports and support callers on the host and in containers. Do not require a fixed host port, hosts-file edits or application transport code. Scope any additional certificate trust to the relevant workload or container. Preserve TLS validation and machine-wide trust settings.

For LocalStack Azure, a missing required activation token leaves the emulator resource in `FailedToStart` without creating its container. The missing token alone does not make `StartAsync` throw. An activated container can still lack Azure access: check local ARM access before deployment and report an entitlement denial distinctly. Floci Azure gets no LocalStack activation binding. Neither failure selects another backend or real Azure.

## Qualification

In run mode, reject an eligible resource left on the real provisioning path before startup. Send deployments only to the selected emulator. A failed deployment or an unsafe output must fail the dependent path without reporting success or falling back to a public endpoint. Complete the **current** provisioning task after the pipeline creates its steps and after output validation. Completing an earlier task can leave the application waiting indefinitely.

For each backend verify dynamic ports, certificate validation, readiness, `WaitFor` and Azurite data isolation. The [Azure roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md#az--azure-package) tracks the outstanding evidence.
