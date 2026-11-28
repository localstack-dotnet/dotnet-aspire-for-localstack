---
status: accepted (17.0, implementation pending)
---

# Typed Azure resources are adopted and provisioned on the emulator

The Azure package keeps Aspire's own typed Azure resources (`AddAzureStorage().AddBlobs()` and the rest) as the API, so an AppHost moves to real Azure unchanged when the emulator is disabled. While an Azure cloud emulator is enabled, the package adopts each Bicep-provisioned resource: it marks the resource with Aspire's public `EmulatorResourceAnnotation` so Aspire's provisioner skips it, compiles its Bicep to ARM, deploys the template to the emulator's ARM endpoint, maps the outputs, and completes the resource's provisioning task from a public pipeline step before workloads start.

Aspire 17's Azure provisioner has internal, hard-coded ARM options; there is no public way to point it at another endpoint. Adoption uses only public API and was proven against Aspire 17.0.0 in internal evidence, 2026-11-28, "Aspire 17 experiments" (X14 and X14b).

The bridge is service-agnostic, like the AWS bridge: it keeps no list of supported services, and the emulator's own coverage decides what works. A deployment the emulator rejects stops the AppHost with the emulator's error. Address mapping and the real-Azure host check work by Azure host-suffix rules.

**Considered options:** reflection into the internal provisioner breaks with Aspire releases; package-specific Azure resource types are a new API that cannot switch to real Azure unchanged. The preferred long-term path is a public ARM endpoint and credential option in Aspire, which this project will request; it would replace the package's deployer.

**Consequences:** the emulator is redeployed on every start, with no deployment-state cache, and nothing in run mode requests a token from Entra ID. Publish output describes real Azure.
