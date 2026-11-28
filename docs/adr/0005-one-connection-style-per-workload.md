---
status: accepted (17.0, implementation pending)
---

# Each workload has exactly one connection style

An auto-wired workload gets exactly one connection style: the LocalStack.Client style (`LocalStack__*` settings, for apps that use the LocalStack.Client package) or the AWS SDK style (the standard AWS endpoint, region and credential settings). Giving one workload both sets of settings misroutes it silently, because the two packages resolve endpoints differently. .NET projects default to the LocalStack.Client style on every AWS backend, and other workloads default to the AWS SDK style. A per-workload override selects another style, including contained.

The hosting package no longer depends on the LocalStack.Client package: it keeps the `LocalStack__*` setting names as its own constants, so apps that use LocalStack.Client keep working without the hosting package pulling it in.

**Consequences:** the LocalStack.Client style also carries the standard AWS endpoint and region settings, set to the same emulator and the same region as the `LocalStack__*` settings, so plain AWS SDK code in a .NET project reaches the emulator instead of the real cloud. It stays one style, because every setting points at one emulator. The published LocalStack.Client 3.0.0 already auto-wires and signs consistently when the values are identical; a contract test in the LocalStack.Client repository pins that behavior on every AWS backend, and this package depends on it. Precedence when the values conflict is a LocalStack.Client decision (localstack-dotnet-client #27) and never arises from this package's settings.
