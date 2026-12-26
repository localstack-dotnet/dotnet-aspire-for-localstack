---
status: accepted (17.0, implemented by workload auto-wiring and the identity sentinel)
---

# Auto-wire by reach and inspect every workload

Date: 2026-12-23

While a cloud emulator is enabled, no identity that the AppHost can see or hand out may reach a workload that is not auto-wired to that emulator. Host processes (projects, executables and language app resources) inherit the AppHost's environment and the developer's ambient identity, so every host process is auto-wired, with or without a reference. AWS local tools get their own treatment, because their bundled SDK mis-signs requests when they receive a custom endpoint setting.

For AWS, treat a Dockerfile build as application code. A prebuilt container needs an [AWS signal](../../GLOSSARY.md#auto-wiring): a connection-style selection, a reference to the enabled emulator or SDK configuration, or a reference to an AWS resource. Count a single CloudFormation output or CDK construct when the model identifies its consumer. Never infer use from a URL, a variable name or other string content.

`WaitFor(stack)` alone orders startup. If two containers wait for the same stack and only one consumes an output, only that consumer gets AWS settings absent another signal. Match the consumer, not merely the presence of a reference somewhere on the stack. If a supported integration cannot distinguish a reference from a wait, preserve and document the broader behavior for that case. Auto-wiring itself adds no emulator wait or dashboard relationship; see [explicit references](0007-emulators-are-endpoint-resources.md).

Inspect every workload, including containers that receive no settings. Reject an unsignalled container's AWS credentials mount before orchestration. The read-only identity sentinel fails an individual workload's start if its visible environment supplies a forbidden identity or real-cloud endpoint. On an auto-wired workload the package owns its cloud's identity settings. Host processes and AWS local tools get AWS config and credentials files of the emulator with one profile, `default`, in place of the developer's, and an empty `AWS__Profile` (and any present alias spelling, including `AWS__AWSProfileName`); on containers remove `AWS_PROFILE`, `AWS__Profile` and `AWS__AWSProfileName` from the model without injecting empty profiles.

Reconcile newly discovered workloads before orchestration. An enabled AWS emulator in run mode requires sequential hosted-service startup: a concurrent start can enter the orchestrator even after an earlier service rejected the model. Reject that configuration early. Do not impose this restriction for disabled AWS declarations. See the [hosting model](../architecture/hosting-model.md#the-identity-sentinel) for when the checks run.

**Considered options:** auto-wiring every workload, including third-party containers such as Redis or Postgres, adds unused settings and startup coupling without safety, and redirects images that read cloud settings for other purposes; auto-wiring only on a reference leaves host processes with the developer's identity; network-level egress control has no public Aspire seam.

**Consequences:** the sentinel checks what is visible when it runs. An environment gathered before attachment, unresolved values and callbacks appended later can escape inspection. The check cannot see credentials embedded in code or images or a profile selected inside the application. It is not a network boundary. Azure has the same isolation goal: an unavailable emulator must not trigger developer login. [ADR 0004](0004-adopt-azure-resources.md) describes the separate evidence required.
