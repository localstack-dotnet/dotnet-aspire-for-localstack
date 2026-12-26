---
status: accepted (17.0, implemented by the per-workload connection styles, the removal of the LocalStack.Client dependency and the standard AWS endpoint and region on the LocalStack.Client style)
---

# Each auto-wired AWS workload has one AWS connection style

Date: 2026-12-20

An auto-wired AWS workload gets one consistent AWS configuration. The LocalStack.Client style supplies `LocalStack__*` settings and matching AWS settings. The AWS SDK style supplies the standard endpoint, region and credentials with LocalStack.Client mode off. Conflicting destinations could otherwise send the same application's requests to different backends. .NET projects default to the LocalStack.Client style on every AWS backend; other application workloads default to the AWS SDK style. A per-workload override takes precedence over the emulator default. `Contained` supplies a local identity without injecting an emulator endpoint. It does not opt into real AWS.

This choice is scoped to AWS. The same workload may also receive [typed Azure references](0004-adopt-azure-resources.md) with their own configuration. AWS local tools have a separate [identity rule](0006-auto-wire-by-reach-inspect-everything.md).

The hosting package no longer depends on the LocalStack.Client package: it keeps the `LocalStack__*` setting names as its own constants, so apps that use LocalStack.Client keep working without the hosting package pulling it in.

**Consequences:** the LocalStack.Client style also carries the standard AWS endpoint and region settings, set to the same emulator and the same region as the `LocalStack__*` settings, so plain AWS SDK code in a .NET project reaches the emulator instead of the real cloud. It stays one style, because every setting points at one emulator. The published LocalStack.Client 3.0.0 already auto-wires and signs consistently when the values are identical; a contract test in the LocalStack.Client repository pins that behavior on every AWS backend, and this package depends on it. Precedence when the values conflict is a LocalStack.Client decision (localstack-dotnet-client #27) and never arises from this package's settings.
