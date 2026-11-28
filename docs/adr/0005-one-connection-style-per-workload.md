---
status: accepted (17.0, implementation pending)
---

# Each workload has exactly one connection style

A routed workload gets exactly one connection style: the LocalStack.Client style (`LocalStack__*` settings, for apps that use the LocalStack.Client package) or the AWS SDK style (the standard AWS endpoint, region and credential settings). Giving one workload both sets of settings misroutes it silently, because the two packages resolve endpoints differently. .NET projects default to the LocalStack.Client style on every AWS backend, and other workloads default to the AWS SDK style. A per-workload override selects another style, including contained.

The hosting package no longer depends on the LocalStack.Client package: it keeps the `LocalStack__*` setting names as its own constants, so apps that use LocalStack.Client keep working without the hosting package pulling it in.

**Consequences:** plain AWS SDK code in a .NET project on the LocalStack.Client style is denied by the real cloud rather than routed. A LocalStack.Client release that honors the standard AWS endpoint setting is a prerequisite of 17.0. With it, the LocalStack.Client style also carries the emulator endpoint, so that code reaches the emulator; it stays one style, because both settings point at the same emulator.
