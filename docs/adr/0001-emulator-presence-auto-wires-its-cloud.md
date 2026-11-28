---
status: accepted (17.0, implementation pending)
---

# Declaring an enabled cloud emulator auto-wires its cloud

An AppHost auto-wires a cloud to its cloud emulator by declaring the emulator (`AddLocalStack`, and the equivalent entry method for each backend), with no second call. `UseLocalStack` is removed. A forgotten auto-wiring call could otherwise leave resources on the real cloud, which is the failure this package exists to prevent, and Aspire's own idiom is bind-by-presence (`AddAzureEnvironment`); Aspire hosting packages have no `Use*` methods.

Each cloud emulator has a configuration switch and is enabled by default. Disabled means no container, no auto-wiring, the real cloud for every resource of that cloud, and one startup log line. The entry method never returns null; the disabled state is a property of the resource, so C#, TypeScript and Go AppHosts share one shape.

**Considered options:** a builder-level verb per cloud (`RunAwsOn`) still needs an error rule for "declared but not auto-wired"; per-resource `RunOn` is the manual plumbing the package removes.

**Consequences:** auto-wiring registers itself idempotently from each entry method, so call order in the AppHost does not matter. An authenticated runtime without a token stops the AppHost before start with the ways out; nothing falls back silently to another image or to the real cloud.
