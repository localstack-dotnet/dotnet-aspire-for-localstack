---
status: accepted (17.0, implementation pending)
---

# One package per cloud, carrying every supported vendor

The AWS package and the Azure package each contain their cloud's bridge and every supported backend for that cloud: LocalStack and Floci. Dependency weight follows the cloud a developer uses, and the bridge-to-backend contract stays internal, so it can change without breaking anyone. The backend folders never reference each other, so splitting a vendor into its own package later is a mechanical extraction.

Package IDs keep the current scheme (`LocalStack.Aspire.Hosting`, `LocalStack.Aspire.Hosting.Azure`) unless the `Aspire.Hosting.*` prefix is shared with this project, in which case they become `Aspire.Hosting.LocalStack` and `Aspire.Hosting.LocalStack.Azure`. The namespace is `Aspire.Hosting.LocalStack[.Azure]` either way.

**Considered options:** vendor × cloud packages with a public bridge package make the bridge public API; one package per vendor or a single package makes every app carry both clouds' dependencies.

**Consequences:** a package named after one vendor also ships another vendor's backend; its description and tags name every backend. Backends are named in public copy, not counted. The AWS Emulator (`aws/aws-emulator`) is not a backend of this package: an official Aspire integration for it belongs in `Aspire.Hosting.AWS`. If one ships, an AppHost that declares it together with this package's AWS cloud emulator has two AWS emulators ([ADR 0003](0003-one-emulator-per-cloud-no-hybrid.md)).
