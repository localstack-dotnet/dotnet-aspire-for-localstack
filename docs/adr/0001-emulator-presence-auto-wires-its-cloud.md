---
status: accepted (17.0, implementation pending)
---

# Declaring an enabled cloud emulator auto-wires its cloud

An AppHost auto-wires a cloud to its cloud emulator by declaring the emulator (`AddLocalStack`, and the equivalent entry method for each backend), with no second call. `UseLocalStack` is removed. A forgotten auto-wiring call could otherwise leave resources on the real cloud, which is the failure this package exists to prevent, and Aspire's own idiom is bind-by-presence (`AddAzureEnvironment`); Aspire hosting packages have no `Use*` methods.

Each declaration has its own configuration switch and is enabled by default. A disabled declaration contributes no container or auto-wiring and is reported at startup. Its builder remains non-null. If another backend is enabled for that cloud, it still auto-wires the cloud. Only when no cloud emulator is enabled for that cloud does the ordinary provider configuration apply.

A reference to a disabled handle has no effect. It never redirects to another backend or adds a wait or dashboard edge. For a container that relies on an explicit signal, reference a common cloud resource or both candidate handles; only an enabled handle contributes a signal. Independent auto-wiring rules still apply.

**Considered options:** a builder-level verb per cloud (`RunAwsOn`) still needs an error rule for "declared but not auto-wired"; per-resource `RunOn` is the manual plumbing the package removes.

**Consequences.** Auto-wiring registers itself idempotently from each entry method, so call order in the AppHost does not matter. A missing required LocalStack AWS token leaves the emulator in `FailedToStart` with a resource diagnostic. No container starts for it. The package never silently chooses another image or the real cloud. See [activation](../architecture/hosting-model.md#activation-is-decided-in-the-emulators-environment).
