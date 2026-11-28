---
status: accepted (17.0, implementation pending)
---

# Cloud emulators are endpoint resources, not connection strings

Cloud emulator resources stop implementing `IResourceWithConnectionString` ([#12](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/12)). A cloud emulator is a set of endpoints, not a database, and connection styles give each workload the settings it needs, so application code never reads an emulator connection string. `WithReference(emulator)` stays as the package's own method: it is the auto-wiring signal for containers and draws the dashboard relationship.

**Consequences:** apps that read `ConnectionStrings__<emulator>` must switch to a connection style; the 13.x-to-17.0 upgrade guide shows how. TypeScript and Go AppHosts receive the emulator's URL and region through the package's exported API rather than through a connection string.
