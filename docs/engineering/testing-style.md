# Testing style

## Test the behavior through its owner

Use TUnit on Microsoft.Testing.Platform. Name a scenario for the consumer behavior it
protects. Derive expected endpoints, identities, errors, and side effects from the contract.
Assert the outcome and include enough context in a failure to identify the resource, backend,
and setting involved.

- Use a builder the test owns for construction-time contracts such as option precedence,
  annotations, and null or disabled paths. Keep the boundary explicit when evaluating a
  callback with a controlled endpoint or a recording client.
- Start a real AppHost or a minimal application graph for lifecycle, network, and provisioning
  behavior. Wait for a resource state or observable operation with a bounded timeout. A
  project reference, model snapshot, or image receipt proves configuration only.
- Reuse fixture plumbing for environment isolation, resource names, ports, readiness, and
  cleanup. Keep scenario inputs and expected outcomes visible in the test. A model test
  should own its application builder without invoking a playground entry point.

## Share scenarios across supported backends

Run the shared contract scenarios on each supported backend, including LocalStack and the
selected second backend, Floci. Keep backend-specific capabilities, configuration, and
assertions in dedicated cases. Scope each exception to the particular expected behavior.
LocalStack current and legacy are runtime profiles of one backend. The checked-in
[runtime validation](../CONFIGURATION.md#shared-runtime-validation-and-trusted-ci) covers
that pair. Floci and composition coverage are delivery requirements for the corresponding
support work.

Cover both success and concrete failure paths where relevant to a scenario:

| Behavior | Evidence to capture |
| --- | --- |
| Identity | Observe the identity used by provisioning, asset upload, and workloads as applicable. Supply a competing ambient identity and prove the intended client still uses the configured local identity. |
| Region and network | Check precedence with distinct region values. Exercise host and container consumers with dynamically allocated ports and assert that each reaches its designated endpoint. |
| Gating | Test enabled, disabled, missing or invalid required settings, and run versus publish where applicable. Assert the promised failure point or no-op, including absence of side effects. |
| Isolation | Use distinct resource names and settings within one graph. Assert each workload reaches its intended resource and another resource or unreferenced workload keeps its own settings. |
| Secrets | Use a test sentinel and verify the intended binding while checking unrelated environments, manifests, logs, and published reports for leakage. Keep real activation credentials in the trusted route. |
| Cancellation | Cancel while readiness, provisioning, or a deferred binding is pending. Bound the wait and verify termination, cleanup, and the reported outcome. |

## Prove the composition matrix

The composition design must enumerate allowed and forbidden combinations before tests assign
expected outcomes. Include mixed AWS local tools and a cloud emulator, and coexistence of
AWS and Azure emulators in one AppHost. Record the selected combinations in the design and
document supported behavior when it ships. See [documentation ownership](documentation.md).

- For each allowed combination, run at least one end-to-end AppHost scenario that exercises
  both sides. Check routing, identities, and isolation at the actual callers, including any
  ordering or readiness guarantee the design makes.
- For each forbidden combination, assert the actionable rejection before starting the
  application. Use recording boundaries or an equivalent guard to prove no provisioning
  attempt or cloud call occurred. Keep network access local for both positive and negative
  scenarios.

Check the executed totals and identities for the selected frameworks, runtime profiles, and
backend cases. A skip or an empty run leaves that case unverified. See
[quality gates](quality-gates.md#choose-checks-for-the-diff).
