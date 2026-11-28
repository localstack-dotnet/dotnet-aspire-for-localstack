# Local cloud emulation for Aspire AppHosts

Language for running an AppHost's cloud resources and workloads against a local cloud emulator instead of a real cloud.

## Clouds and emulators

**Real cloud**:
The provider's own service, such as AWS or Azure, reached with real credentials.
_Avoid_: Live cloud, production, the cloud

**Cloud emulator**:
A local stand-in for one cloud's APIs that an AppHost declares as a resource. An AppHost has at most one cloud emulator per cloud.
_Avoid_: Mock, local cloud, sandbox

**Vendor**:
The project that supplies a cloud emulator, such as LocalStack or Floci. A vendor can supply emulators for more than one cloud.
_Avoid_: Provider, flavor

**Backend**:
One vendor's cloud emulator for one cloud, as this package supports it, for example LocalStack for AWS or Floci for Azure.
_Avoid_: Engine, implementation

**Per-service emulator**:
A local stand-in for a single service of a cloud, such as Azurite or DynamoDB Local, declared separately from a cloud emulator.
_Avoid_: Local service, sidecar emulator

**AWS local tool**:
An AWS-supplied local runner for application code, such as the Lambda test tool or the API Gateway emulator. It runs the developer's code; it does not emulate cloud APIs.
_Avoid_: Lambda emulator (as a cloud emulator), local AWS

**Real-cloud hybrid**:
An AppHost in which some resources of a cloud are emulated and others use the real cloud. It is not supported.
_Avoid_: Partial emulation, mixed mode

## Runtimes

**LocalStack runtime**:
An instance of a selected LocalStack container image, with the capabilities enabled by its configuration and entitlements.
_Avoid_: Hobby integration, Community integration, Pro integration

**Legacy runtime**:
A token-free LocalStack container version retained as an explicitly selected compatibility option. The term describes a runtime choice, not a separate integration edition, and does not identify a particular image version or imply feature equivalence with current runtimes.
_Avoid_: Free runtime, Hobby runtime

**Authenticated runtime**:
A LocalStack runtime that requires a platform authentication token to start, with available capabilities determined by its associated plan.
_Avoid_: Paid runtime, Pro runtime

## Auto-wiring

**Auto-wire**:
To direct a cloud's resources, and every workload that could reach that cloud, to its cloud emulator without a further call. Declaring an enabled cloud emulator is what auto-wires the cloud.
_Avoid_: Routing, wiring, binding

**Enabled emulator**:
A declared cloud emulator whose configuration switch is on, so its cloud is auto-wired. When it is off, the cloud's resources and workloads use the real cloud.
_Avoid_: Active emulator, emulation mode

**Adoption**:
Taking a typed Azure resource away from Aspire's own provisioner so that the cloud emulator provisions it instead.
_Avoid_: Displacement, takeover, interception

**Workload**:
A resource that runs application code and may call a cloud, such as a project, an executable or a container.
_Avoid_: Service, consumer, app

**Connection style**:
The one set of settings that points a workload at a cloud emulator. A workload has exactly one: the LocalStack.Client style, the AWS SDK style, or contained.
_Avoid_: Lane, mode, profile

**Contained**:
The connection style of a workload that is neither auto-wired to the emulator nor allowed to reach the real cloud.
_Avoid_: Unwired, opted out, passthrough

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
