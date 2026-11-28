---
status: accepted (17.0, implementation pending)
---

# Auto-wire by reach and inspect every workload

While a cloud emulator is enabled, no identity that the AppHost can see or hand out may reach a workload that is not auto-wired to that emulator. A workload can reach a real cloud only with an identity. Host processes (projects, executables and language app resources) inherit the AppHost's environment and the developer's ambient identity, so every host process is auto-wired, with or without a reference. Containers have no ambient identity, so a container is auto-wired only when it references a resource of that cloud, its SDK configuration, or the cloud emulator. Containers that Aspire builds from a Dockerfile count as application code and are auto-wired without a reference. AWS local tools get their own treatment, because their bundled SDK mis-signs requests when it receives a custom endpoint setting.

Every workload also gets the identity sentinel. It injects nothing and fails a workload's start when it holds an identity or a real-cloud endpoint outside its connection style: for example a container with cloud credentials or a mounted credentials directory and no connection style, or any endpoint setting on a real-cloud host. On an auto-wired workload the package owns the identity settings and removes inherited profile selections.

**Considered options:** auto-wiring every workload, including third-party containers such as Redis or Postgres, adds unused settings and startup coupling without safety, and redirects images that read cloud settings for other purposes; auto-wiring only on a reference leaves host processes with the developer's identity; network-level egress control has no public Aspire seam.

**Consequences:** the guarantee covers identities the AppHost can see or grant. Credentials written into code or baked into an image, and a profile selected by name in code, are outside it. Azure follows the same rule: the emulator identity goes to every auto-wired workload, and the credential chain is pinned to it so an unreachable emulator cannot fall back to a developer login.
