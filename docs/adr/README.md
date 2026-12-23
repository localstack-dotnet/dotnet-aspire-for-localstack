# Architecture decisions

Hard-to-reverse decisions for LocalStack Aspire Hosting, with the reason for each. An ADR records a decision and its trade-off; current behavior is described by the [hosting model](../architecture/hosting-model.md) and the [configuration guide](../CONFIGURATION.md). An accepted ADR says in its status whether its implementation has landed and, once it has, what implemented it.

Terms follow the [glossary](../../GLOSSARY.md).

| ADR | Decision |
| --- | --- |
| [0001](0001-emulator-presence-auto-wires-its-cloud.md) | Declaring an enabled cloud emulator auto-wires its cloud |
| [0002](0002-one-package-per-cloud.md) | One package per cloud, carrying every supported vendor |
| [0003](0003-one-emulator-per-cloud-no-hybrid.md) | One cloud emulator per cloud and no real-cloud hybrid |
| [0004](0004-adopt-azure-resources.md) | Typed Azure resources are adopted and provisioned on the emulator |
| [0005](0005-one-connection-style-per-workload.md) | Each auto-wired AWS workload has one AWS connection style |
| [0006](0006-auto-wire-by-reach-inspect-everything.md) | Auto-wire by reach and inspect every workload |
| [0007](0007-emulators-are-endpoint-resources.md) | Cloud emulators are endpoint resources, not connection strings |
| [0008](0008-emulator-inventory-and-command-access.md) | Group emulator resources by service and delete only from the dashboard |
