# Local cloud emulation for Aspire AppHosts

Language for running an AppHost's cloud resources and workloads against a local cloud emulator instead of a real cloud.

## Clouds and emulators

**Cloud**:
The platform whose resources an application uses, such as AWS or Azure.
_Avoid_: Vendor, backend

**Real cloud**:
The provider's own service, such as AWS or Azure, reached with real credentials.
_Avoid_: Live cloud, production, the cloud

**Cloud emulator**:
A local stand-in for one cloud's APIs that an AppHost declares as a resource. An AppHost can enable at most one cloud emulator per cloud.
_Avoid_: Mock, local cloud, sandbox

**Vendor**:
The project that supplies a cloud emulator, such as LocalStack or Floci. A vendor can supply emulators for more than one cloud.
_Avoid_: Provider, flavor

**Backend**:
One vendor's emulator for one cloud, for example LocalStack for AWS or Floci for Azure. Changing the version of that emulator does not change the backend.
_Avoid_: Engine, implementation

**Capability**:
A specific behavior verified on a backend under stated conditions, such as publishing and reading back CDK assets. A service listing or health response alone does not establish a capability.
_Avoid_: Blanket service support

**Resource inventory**:
The resources found inside a running emulator, grouped by service. For example, the SQS inventory includes queues created by an application after startup.
_Avoid_: Supported services, service health, AppHost declarations

**Cloud bridge**:
The part of a cloud package that connects Aspire's resources, provisioning and workload configuration to the chosen backend. The backend decides how to start its emulator and how to tell when it is ready.
_Avoid_: Provider, public plugin

**Per-service emulator**:
A local stand-in for a single service of a cloud, such as Azurite or DynamoDB Local, declared separately from a cloud emulator.
_Avoid_: Local service, sidecar emulator

**AWS local tool**:
An AWS-supplied local runner for application code, such as the Lambda test tool or the API Gateway emulator. It runs the developer's code; it does not emulate cloud APIs.
_Avoid_: Lambda emulator (as a cloud emulator), local AWS

**Real-cloud hybrid**:
Using both emulated and real resources of the same cloud. Local AWS with real Azure, or the reverse, is a permitted cross-cloud combination.
_Avoid_: Partial emulation, mixed mode

## Runtimes

**Runtime**:
The particular version of a backend in use.
_Avoid_: Backend, runtime profile

**Runtime profile**:
A category of runtime used for qualification. Legacy and current are two profiles of the same LocalStack AWS backend.
_Avoid_: Separate backend, edition

**LocalStack runtime**:
An instance of a selected LocalStack container image, with the capabilities enabled by its configuration and entitlements.
_Avoid_: Hobby integration, Community integration, Pro integration

**Legacy runtime**:
A token-free LocalStack container version retained as an explicitly selected compatibility option. The term describes a runtime choice, not a separate integration edition, and does not identify a particular image version or imply feature equivalence with current runtimes.
_Avoid_: Free runtime, Hobby runtime

**Authenticated runtime**:
A LocalStack runtime that requires a platform authentication token to start, with available capabilities determined by its associated plan.
_Avoid_: Paid runtime, Pro runtime

**Container lifetime**:
How long a particular emulator container is kept, including whether it survives the AppHost stopping.
_Avoid_: Data persistence

**Data persistence**:
The ability to recover a service's data after replacing the emulator container and reusing its storage. Keeping the same container running does not demonstrate persistence.
_Avoid_: Container lifetime

**Advertised URL**:
An address returned by the emulator, such as an SQS queue URL. It can differ from the endpoint the application uses to contact the emulator.
_Avoid_: Configured endpoint, when describing an address in a response

## Auto-wiring

**Auto-wire**:
To direct a cloud's resources, and every workload that could reach that cloud, to its cloud emulator without a further call. Declaring an enabled cloud emulator is what auto-wires the cloud.
_Avoid_: Routing, wiring, binding

**Enabled emulator**:
A declared cloud emulator selected to auto-wire its cloud. A disabled declaration contributes nothing, even if another emulator for that cloud is enabled.
_Avoid_: Active emulator, emulation mode

**Adoption**:
Taking responsibility for local provisioning of an existing typed Azure resource while keeping its declaration and references. In the adoption fallback, Aspire's normal provisioner no longer provisions that resource.
_Avoid_: Displacement, takeover, interception

**Workload**:
A resource that runs application code and may call a cloud, such as a project, an executable or a container.
_Avoid_: Service, consumer, app

**AWS signal**:
Evidence that a workload uses AWS, such as a reference to a stack output or an explicit choice of AWS connection style. A startup dependency alone does not establish use.
_Avoid_: Any relationship, startup order

**Connection style**:
The AWS configuration chosen for an application workload: LocalStack.Client, AWS SDK or contained. It does not prevent the same workload from using Azure resources.
_Avoid_: Lane, mode, profile

**Contained**:
The AWS connection style that supplies a local identity without injecting an emulator endpoint. It keeps identity checks in force and does not grant real-cloud access.
_Avoid_: Unwired, opted out, passthrough

**Required service**:
An explicit request that a named service be ready on the selected backend. It needs a backend mapping and observable status. An ordinary SDK call makes no such startup request.
_Avoid_: Supported operation, service allowlist

## Identity and safety

**Ambient identity**:
A cloud identity that a workload inherits from the developer's machine without the AppHost granting it, such as a cloud CLI login or a default profile.
_Avoid_: Default credentials, machine credentials

**Granted identity**:
A cloud identity that the AppHost model hands to a workload.
_Avoid_: Injected credentials

**Composition guard**:
The check that rejects an unsupported combination of cloud emulators, per-service emulators and resources before anything starts.
_Avoid_: Validator, preflight

**Identity sentinel**:
The read-only check that stops a workload from starting while it holds a cloud identity or a real-cloud endpoint outside its connection style.
_Avoid_: Guard (for this check), firewall
