# Slop review

Date: 2026-12-26

What slop means in this repository, how to recognize it, and the rubric that every change and
every review applies. It complements [coding style](coding-style.md) and
[testing style](testing-style.md): they say how to write code and tests, and this page says how to
recognize text that should not have been written.

## Definition

**Slop** is code, a test, configuration, or prose whose cost to verify and maintain exceeds the
value it adds. It compiles, passes the gate, and looks plausible, yet it has at least one of these
properties:

- **removable:** deleting or simplifying it loses no behavior and no information;
- **unrequested:** no stated purpose of the change needs it;
- **out of place:** it ignores an existing API, seam, convention, or canon rule;
- **unproven:** no check would fail if it were wrong, or its author cannot explain it.

Every line that is merged needs someone who can vouch for it.

Slop differs from technical debt. Debt is a deliberate, priced trade-off that announces itself
through friction. Slop is usually nobody's decision. It looks clean and green, and it grows with
volume and with parallel work that cannot see its own prior art. It is prevented at the gate and
swept continuously; it is not paid down later.

## Not slop here

These look like slop to a generic pass and are not:

- A test that shipped in a published release ([gardening](#gardening)).
- `ConfigureAwait(false)` in product code: the analyzer policy requires it.
- A one-implementation internal interface that tests substitute. It is a seam
  ([coding style](coding-style.md) §2), though R2 below still applies when it duplicates an
  abstraction of the base class library.
- Generated output's own shape. It is judged as shipped product, and fixed in the generator, never by
  hand.
- One expectation per backend, where the product code or the emulator differs.
- Similar literals that stand for different contracts, such as the pins of an independent package
  consumer.
- An `#if` that an analyzer rule forces on one target framework.
- A metadata override on one reference that has a real effect on the build.
- A migration adapter that protects an existing caller.
- A narrow workaround at an upstream boundary that meets all four
  [conditions for it](deviation-protocol.md#a-workaround-at-an-upstream-boundary).
- A suppression that follows the [suppression policy](#suppression-policy).

## Catalog

Each pattern has an ID that reviews and findings cite. Severity follows impact: **H** hides wrong
behavior or makes a gate lie, **M** costs maintainability or consistency across features, and **L**
is noise.

### Production code

| ID | Pattern | Severity |
| --- | --- | --- |
| SLOP-01 | A parallel abstraction for a concern that an existing API, Aspire, or a seam already covers | M |
| SLOP-02 | A near-duplicate helper or idiom in another feature or backend | M |
| SLOP-03 | A speculative abstraction: an interface, factory, or options type with no named reason | M |
| SLOP-04 | A one-call wrapper that adds no policy, or a half-applied abstraction | L–M |
| SLOP-05 | Misplaced defense: guards on internal invariants, missing guards at real boundaries | L / H |
| SLOP-06 | Error masking: catch and continue, catch and return a default, a comment-only catch | H |
| SLOP-07 | A silent fallback chain that turns a failure into a valid-looking result | H |
| SLOP-08 | A null-forgiving `!` with no stated guarantee | M |
| SLOP-09 | Comment slop: restating, history narration, plan residue, a stale rationale | L / M when stale |
| SLOP-10 | Dead code and leftovers from an abandoned approach | M |
| SLOP-11 | Scope creep: a drive-by rewrite, an unrequested option or feature | M |
| SLOP-12 | `CancellationToken.None` or `default` passed to get past a rule | M |
| SLOP-13 | Background work with no owner and no fault path | M–H |
| SLOP-14 | A policy literal repeated instead of one named constant | L–M |
| SLOP-15 | Private-method soup: stateful chains spread over many small members | M |
| SLOP-16 | Suppression sprawl: thresholds raised, one rule silenced through several channels | H |
| SLOP-17 | An unverified claim: a setting, flag, rule ID, or number nobody checked | M–H |
| SLOP-18 | Generic naming and boolean parameters that hide intent | L |
| SLOP-19 | Reinventing what the base class library or Aspire already provides | L–M |
| SLOP-20 | Async elision applied inconsistently | L |
| SLOP-21 | A target-framework or OS `#if` that duplicates a platform helper | M |
| SLOP-22 | A process, handle, or disposable with no named owner | H |
| SLOP-23 | Suppression rot: an exemption that no longer suppresses anything, or whose reason is false | M |
| SLOP-24 | A workload, or the AppHost itself, that can reach the real cloud without anyone being told while an emulator is on | H |

### Tests

| ID | Pattern | Severity |
| --- | --- | --- |
| SLOP-T01 | An expected value taken from running our own implementation | H |
| SLOP-T02 | A test weakened or edited to go green, or production code special-cased for a test | H |
| SLOP-T03 | A hollow or boolean-collapsed assertion, or a branch whose defect no check would catch | M–H |
| SLOP-T04 | Copy-pasted arrange instead of a builder | M |
| SLOP-T05 | Redundant tests and oversized test classes | M |
| SLOP-T06 | Asserting implementation detail instead of the contract | L–M |
| SLOP-T07 | A verdict decided by the clock | M–H |
| SLOP-T08 | A test for a case the public contract cannot produce, or of upstream behavior that no workaround here relies on | L |
| SLOP-T09 | Snapshot auto-accept | H |
| SLOP-T10 | A test of a test helper that could not silently give a wrong result | M |

### Prose, configuration, build, and generator

| ID | Pattern | Severity |
| --- | --- | --- |
| SLOP-P01 | A copied canon rule that drifts from its owner | M |
| SLOP-P02 | Configuration appended instead of merged: duplicate globs, repeated reasons | L |
| SLOP-P03 | Filler in commits, pull requests, and ADRs | L |
| SLOP-P04 | An XML summary that only restates the member name | L |
| SLOP-P05 | Mechanism narrated in a public `<summary>`, where it reads as contract | M |
| SLOP-B01 | A framework list, version, or branch name copied from the file that owns it | M |
| SLOP-B02 | Runner setup repeated instead of the shared composite action | M |
| SLOP-B03 | A hand-written setup step beside a supported tool or SDK mechanism | M |
| SLOP-B04 | A project given a role it does not have, with a switch to silence the effect, such as `IsAspireHost` on a test project plus `ASPIRE_SUPPRESS_CLI_RUN_HOOK` | M |
| SLOP-G2 | A generator input row whose value the generator can already derive | M |
| SLOP-G3 | A magic marker written in several generator files instead of one owner | L–M |
| SLOP-G4 | A fixed per-item template that a shared base could carry | M |
| SLOP-G5 | Placeholder XML summaries in generated output | M |

## Rubric

Apply the rubric per file or per feature, after the gate is green. Do not flag what the gate already
catches. Each item is pass, fail, or not applicable, and a fail names its reason.

### Rubric for production code

- **R1. It earns its place.** Deleting or simplifying the construct would lose behavior or
  information. A wrapper exists because it adds policy, such as error mapping that callers rely on.
- **R2. One abstraction per concern.** Look in the base class library, Aspire, and the existing seams
  first. A substituted seam that duplicates `TimeProvider`, for example, fails this item even though it
  passes R3.
- **R3. Every interface names its reason:** a seam that tests substitute, a public extension
  point, or DI composition. Every option has a caller that sets it.
- **R4. Guard at boundaries, trust nullable annotations inside.** Public entry points guard their
  arguments. Internal code does not re-check what the annotations prove.
- **R5. No masked errors.** A catch rethrows, filters, or converts the error into a typed outcome
  the caller sees. It never returns a default. A best-effort swallow follows the suppression policy
  below.
- **R6. No silent fallback.** A degraded path is visible to the caller or in the result.
- **R7. Every `!` states its guarantee** in one sentence, or it goes.
- **R8. Cancellation flows.** `CancellationToken.None` appears only with a stated reason, for
  example a shutdown that must finish after the caller canceled.
- **R9. Comments say why, in the present tense.** No restating, no plan numbers, no history, no
  documentation paths ([documentation](documentation.md#references)). A rationale stays true for the
  code beside it.
- **R10. One source per policy constant,** including values that Aspire or the emulator fixes.
- **R11. Scope.** Every hunk traces to the stated purpose of the change.
- **R12. Suppressions follow the policy below.**
- **R13. Background work has an owner and a fault path.** A task that is started and not awaited
  is either stored and observed by its owner, or its comment states what owns it and where its
  faults go, and the code backs that claim.
- **R14. A multi-target fork earns its place.** Each `#if` names the API gap that no shared helper
  covers, or the analyzer rule that forces it. A gap that stays open is recorded in
  [Upstream Watch](../upstream-watch.md), with what was tried.
- **R15. Every process, handle, and disposable has a named owner.** No disposable is captured by a
  discarded task.
- **R16. Isolation holds.** With an emulator on, the change opens no silent way to the real cloud, and
  state meant for one resource does not reach another. The backends of a cloud, and a workload with and
  without a reference, agree wherever the [feature table](../feature-table.md) says so.

### Rubric for tests

- **T1. The oracle comes from the contract:** what this package promises, upstream's pinned source or
  documentation, or a request or response that was observed and kept as test data. It is never pasted
  from our own output.
- **T2. The test fails if the change is reverted.** A fix shows red, then green. Characterization
  tests that pin behavior a rewrite keeps are proven by a named mutant instead of T2's
  red-then-green.
- **T3. Assertions state intent and print a useful failure:** the resource, the backend, and the value
  it saw. An assertion that reports only `false` does not.
- **T4. Arrange goes through builders.**
- **T5. Existing assertions are not weakened** in a fix without a recorded decision and the upstream
  evidence that the old expectation was wrong.
- **T6. Assert the contract,** not implementation detail.
- **T7. The event decides, never the clock** ([testing style](testing-style.md) §6).
- **T8. The case is reachable** through the public contract.
- **T9. Tests of string-shaping code cover the boundaries:** separators at both ends, and escape
  characters next to quotes.
- **T10. It earns its place.** Deleting the test would let a named defect through unnoticed
  ([testing style](testing-style.md#1-a-test-protects-the-product) §1).

### Rubric for prose and configuration

- **P1.** One canonical home, with relays elsewhere. No duplicated globs or conditions, and one
  shared reason instead of copies.
- **P2.** A `<summary>` says what the member is for, in more than its name, in about 40 words or
  fewer. Mechanism detail goes in `<remarks>`.
- **P3.** A new claim that Aspire, one of its integrations, an SDK, LocalStack, or Floci cannot do
  something gives or links the result of each check
  ([workflow](workflow.md#claims-about-aspire-its-integrations-and-the-emulators)).

## Suppression policy

A suppression silences a gate, so it is rare and visible:

- **It names the rule and its reason,** and the reason is true for the code beside it.
- **It has the maintainer's approval.** A new suppression is called out in the pull request body, with
  the exact diagnostic and the affected scope. The
  [suppression ledger](quality-gates.md#repository-checks) records it.
- **One channel per rule per file.** The channels are:
  - `slopwatch-ignore`;
  - `#pragma warning disable`;
  - `[SuppressMessage]`;
  - `<NoWarn>` in a project file or a shared build file, or `#:property NoWarn` in a file-based app;
  - `.editorconfig` severities and `.globalconfig`.
- **A best-effort swallow** is a failure the caller cannot act on, such as cleanup after the
  outcome is already decided. It uses a reason-bearing `slopwatch-ignore: SW003` comment that
  says where the failure is observed. A discarded `Try…` result is not a substitute.
- **It names the condition that removes it.** A suppression that no longer suppresses anything is
  removed, and so is one whose reason is no longer true.

The preferred order is the code fix, then a narrow per-rule arbitration that names the winning rule
([analyzer policy](quality-gates.md#analyzer-policy)), then a suppression.

## How review uses this

- Read the complete diff: deletions, project files, CI conditions, and prose included. The gate checks
  only its own patterns; review covers the rest.
- A review of a design, a plan, or a feature first compares it with the [vision](../VISION.md): which
  rows of the [feature table](../feature-table.md) it serves, and what it leaves out without saying so.
- Every review also answers "what can be deleted?" for the code, tests, configuration, and prose in the
  diff. A finding that asks for one more guard or test names the realistic failure it prevents.
- A reviewer judges independently before reading the pull request description, cites catalog IDs
  and rubric items at file and line, and flags only what is above a confidence bar.
- A reviewer from a different model family than the author's reviews every change that a model
  drafted.
- Every finding the change does not fix gets a record ([findings](workflow.md#findings)).

## Gardening

After a wave of work, and after every release, one pass over the commits, reverts, review findings, and
the tests added. The project lead owns it and reports how much the tests grew and why:

1. A mistake that happened twice is a class. Fix the class, not the instance.
2. Take the highest level that works: remove the second way of doing it, then a type or analyzer,
   then a guard whose message names the fix, then a test of behavior. Prose comes last, and only
   for a judgment call, because nothing fails when a contributor skips it.
3. Show that a new guard fails on the real mistake.
4. Delete the prose that a guard now enforces.
5. When a kind of slop keeps coming back, find the instruction that asks for it (a template, a brief,
   a rule here) and fix that too. Deletion alone does not last.

**Published tests stay.** A test that shipped in a published release is not removed, merged, skipped, or
weakened, and what it runs on stays with it. A preview is no release. A test that was moved, renamed, or
split since then is still published. That another test catches the same defect changes nothing. Whoever
thinks that one should go asks the maintainer. The rest of this section is about newer tests, which are
pruned without asking.

After every release, prune the tests once. Count the tests and lines added since the last release,
find out why they were added, and delete those that protect nothing that
[testing style](testing-style.md#1-a-test-protects-the-product) §1 names. The pull request names each
one, the defect it caught, and what catches that defect now.

Before tests are deleted in bulk, two independent readers judge each one, agents from two different
model families. Only a test that both would delete is a candidate. If it covers something that §1
protects, break that with all the proposed deletions applied: when no other check fails, the test
stays. Without a second model family there is no bulk deletion.
