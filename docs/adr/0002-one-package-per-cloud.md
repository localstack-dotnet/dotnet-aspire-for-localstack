---
status: accepted (17.0; TypeScript and Go AppHosts for Azure are pending)
---

# One package per cloud, carrying every supported vendor

The AWS package and the Azure package each contain their cloud's bridge and every supported backend for that cloud: LocalStack and Floci. Dependency weight follows the cloud a developer uses, and the bridge-to-backend contract stays internal, so it can change without breaking anyone. The backend folders never reference each other, so splitting a vendor into its own package later is a mechanical extraction.

The package IDs are `LocalStack.Aspire.Hosting` and `LocalStack.Aspire.Hosting.Azure`. The namespaces are `Aspire.Hosting.LocalStack` and `Aspire.Hosting.LocalStack.Azure`.

## Module boundaries

An AppHost author chooses a cloud package, then declares a backend through its own entry method. For equivalent capabilities, expose the same fluent API and preserve the resource declarations, references and workload SDK calls. Keep vendor-specific options on the relevant backend instead of providing no-op methods on its sibling.

The 17.0 AppHost entry names are `AddLocalStack` and `AddFlociForAws` for AWS, `AddLocalStackForAzure` and `AddFlociForAzure` for Azure. Keep the established AWS entry without a second alias. These methods select the emulator in the AppHost, not the SDK client in the application.

### AppHost languages

Treat TypeScript and Go as first-class AppHost languages across both packages. For every Hosting feature, expose all behavior the generated Aspire SDKs can represent and test it against the C# behavior. Document a specific limitation when parity is impossible. A preview label does not narrow this goal.

Keep one .NET implementation. Aspire generates the language bindings. If an upstream method is missing from the generated SDK, distinguish an export gap from a missing operation. Prefer the upstream export; any necessary adaptation belongs at the shared .NET boundary and delegates to the existing operation. Do not maintain language-specific provisioning or emulator logic.

### Cloud and vendor responsibilities

| Owner | Responsibility |
| --- | --- |
| AWS bridge | Connect the official AWS resources, CloudFormation, CDK bootstrap and assets, event sources and [workload settings](0005-one-connection-style-per-workload.md) to the selected AWS endpoint and identity. |
| Azure bridge | [Adopt typed Azure resources](0004-adopt-azure-resources.md), deploy their templates, validate outputs and complete provisioning before dependent workloads start. |
| Each vendor backend within its cloud | Own the image, activation, listeners, advertised addresses, health and readiness, logging, persistence and vendor-specific capabilities. |

The bridge depends on its cloud's internal contract. For example, it can ask for an endpoint and wait for readiness without choosing a health route by vendor name. A backend never depends on its sibling. A feature unique to one backend, such as LocalStack activation, stays on that backend's API.

For AWS, use `Microsoft.Extensions.Logging.LogLevel` for shared logging behavior after verifying each mapping. Leave vendor-only levels available through native settings. `WithDataVolume()` pairs the correct volume mount with the backend's persistence setting where supported. It is distinct from [container lifetime](../../GLOSSARY.md#runtimes) and cannot guarantee persistence for every service or license. Keep the socket helper explicit and leave ordinary service switches to `WithEnvironment`.

Extract cloud-neutral mechanics as internal source shared by the two projects when both need them. Endpoint views and scheduling health checks are candidates. Keep identity rules and provisioning with their cloud, and the health predicate with its backend. This avoids a public plugin contract or an extra runtime package.

### Backend swaps and independent delivery

For AWS, provision a queue from the same stack and let the same application send and receive a message. For Azure, deploy the same typed Storage account and let the application write and read a Blob. Swap the vendor declaration and its private configuration, leaving the resource declarations, references and SDK calls intact. A container reporting healthy does not establish either result.

The AWS stable release can proceed independently of Azure. Azure preview requires both Azure backends. Its flagship playground and acceptance test run one workload that consumes an SQS message and writes the payload to Blob storage. Exercise both same-vendor pairs and both mixed-vendor pairs from host and container workloads on every supported target framework. Check the bytes independently on the selected backends. Changing one cloud's emulator must not change the other cloud's identity, endpoints or readiness.

These are acceptance requirements, not a report of runtime support. A service's presence in a catalog, its status in a health response and the success of a particular operation are three different observations.

## Alternatives and consequences

**Considered options:** vendor × cloud packages with a public bridge package make the bridge public API; one package per vendor or a single package makes every app carry both clouds' dependencies.

**Consequences:** a package named after one vendor also ships another vendor's backend; its description and tags name every backend. Backends are named in public copy, not counted. The AWS Emulator (`aws/aws-emulator`) is not a backend of this package: an official Aspire integration for it belongs in `Aspire.Hosting.AWS`. If one ships, an AppHost that declares it together with this package's AWS cloud emulator has two AWS emulators ([ADR 0003](0003-one-emulator-per-cloud-no-hybrid.md)).
