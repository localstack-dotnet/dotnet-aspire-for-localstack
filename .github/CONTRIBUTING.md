# Contributing to LocalStack for .NET Aspire

Bug reports, documentation fixes, ideas and pull requests are welcome. A small fix needs no
agreement in advance.

You can contribute with Git and the .NET tools below. Whatever tools you use, AI tools included,
review your changes yourself before you submit them, and be ready to explain them.

## A small pull request

1. **Branch, or edit on GitHub.** Fork the repository. Clear the box "Copy the `master` branch
   only", because your fork needs `release/17.0` too. In your clone, create a branch from it:

   ```bash
   git checkout -b fix/short-description origin/release/17.0
   ```

   For a documentation fix, you can also edit the file on GitHub, which creates the fork and the
   branch for you.
2. **Change one thing.** A pull request that does one thing is reviewed sooner.
3. **Run the check that applies.**
   - A change to only Markdown files or `LICENSE` needs no local check. Try a command that you add
     or change.
   - Any other change needs the local check: see [Build and test](#build-and-test).
4. **Open the pull request against the current integration branch, `release/17.0`.** `master` holds
   the last release. Fill in the [pull request template](PULL_REQUEST_TEMPLATE.md): what changed and
   why, the linked issue, and what you ran. Commit messages follow the rules under
   [Commits](#commits).

Then:

- **CI.** Your pull request shows the `CI result` check. A code change normally runs on Windows,
  Linux and macOS. A pull request that changes only Markdown or `LICENSE` skips the build and the
  tests and runs the repository checks on Linux. They compile the complete C# examples in the README
  and the guides, so when you change one, CI tells you whether it still builds.
- **Review.** The maintainer reviews the change. We aim to respond within 48 hours.
- **Merge.** When its `CI result` check is green and the review found nothing blocking, the pull
  request can merge. [Commits and CI](../docs/engineering/workflow.md#commits-and-ci) has the exact
  rules. The change is complete when the CI run of the merge commit is green. A merge of only
  Markdown and `LICENSE` skips the build and test jobs and runs the repository checks.

For anything larger than a small fix, start a discussion under
[Ideas](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/ideas)
first, so that the approach is agreed before you spend the time. Issues with the
[`good first issue`](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/labels/good%20first%20issue)
label, when there are any, are small, self-contained, and do not require reading the hosting model
to start.

The issue list holds work that a person outside the project can act on or follow. The maintainer's
own backlog is in the public
[Aspire Hosting roadmap](https://github.com/localstack-dotnet/.github/blob/main/roadmap/aspire-hosting.md).

To ask a question, use the
[Q&A discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/q-a).
To propose a feature, start a discussion under
[Ideas](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/ideas)
with what you want to do. To report a bug, use the
[bug form](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/new/choose),
with a small AppHost that shows it, the emulator and its version. To report a vulnerability, follow
[SECURITY.md](SECURITY.md); never open a public issue for one.

## Set up for a code change

You need:

- the .NET SDK that [`global.json`](../global.json) pins, and the latest .NET 10 runtime patch for
  the `net10.0` tests (the .NET 10 SDK carries it);
- the SDK that
  [`tests/compatibility/LocalStack.Consumer/global.json`](../tests/compatibility/LocalStack.Consumer/global.json)
  pins, for the consumer check;
- [Node.js](https://nodejs.org/), for the clone detector of the local check;
- [Docker](https://docs.docker.com/get-docker/) and the pinned AWS CDK CLI
  ([CDK tooling](#cdk-tooling-and-bootstrap-template)), for the integration tests only;
- Git.

Docker is there because the integration tests start real LocalStack and Floci containers. In your
clone:

```bash
git clone https://github.com/YOUR-USERNAME/dotnet-aspire-for-localstack.git
cd dotnet-aspire-for-localstack
dotnet tool restore
npm ci --prefix tools/jscpd --ignore-scripts
```

`dotnet tool restore` installs the repository's local tools. The last line installs the clone
detector. The build fetches the matching Aspire CLI itself, so you install none.

No test needs an account at AWS or Azure. Every test host drops the cloud settings of your shell and
starts with empty AWS files. In the AWS container tests a guard also refuses an AWS SDK request of
the test process that would go anywhere but to an emulator
([how](../docs/engineering/quality-gates.md#keep-integration-tests-off-real-aws)). The tests against
the current LocalStack image need the environment variable `LOCALSTACK_AUTH_TOKEN`. A pull request
does not run them; CI runs them after the merge. For a pull request it runs the older LocalStack,
which needs no token, and Floci.

`external/` holds read-only upstream checkouts. Never edit them by hand.

## Build and test

Build, then run the tests you are working on. This runs every AWS unit test class whose name
contains `HealthCheck`:

```bash
dotnet build --configuration Release
dotnet test --project tests/Aspire.Hosting.LocalStack.Unit.Tests --configuration Release --no-build -- --treenode-filter "/*/*/*HealthCheck*/*"
```

The tests use [TUnit](https://tunit.dev/) on Microsoft.Testing.Platform.

**Before you open a pull request for a code change, run the local check.**
[Completion gate](../docs/engineering/quality-gates.md#completion-gate) lists its steps and their
commands: the static steps, the repository's own checks, and the unit tests. It also says which
container suites a change needs. Run it on a machine that is doing nothing else, because several
tests start real processes and have time limits.

The local check is not the verdict: CI is.

## What the analyzers ask of you

Every compiler and analyzer warning is an error, so the first build of new code can fail. A
diagnostic names the rule id and what the rule wants. Example diagnostic:

```text
error CA2007: Consider calling ConfigureAwait on the awaited task
```

| Rule id | What it asks |
|---|---|
| `CA2007`, `MA0004`, `VSTHRD111` | Product code awaits with `ConfigureAwait(false)`. Tests are exempt. |
| `CS1591` | A public type or member in product code has an XML documentation comment. Tests are exempt. |
| `RS0030` | The code calls a banned API. The message names the replacement. [`BannedSymbols.txt`](../BannedSymbols.txt) and [`BannedSymbols.Clock.txt`](../BannedSymbols.Clock.txt) hold the lists: for example, the packages take time from a `TimeProvider`, so `DateTime.UtcNow` and `Task.Delay(TimeSpan)` are banned there. |
| A formatting difference from `dotnet format` | Run the same command without `--verify-no-changes` to apply the fix. |

Other ids come from the .NET SDK's analyzers (`CA`, `IDE`), Meziantou (`MA`), Roslynator (`RCS`),
Sonar (`S`), Visual Studio Threading (`VSTHRD`), the System.IO.Abstractions analyzers (`IO`), and,
in tests, TUnit and NSubstitute (`NS`). The tools and their tests reach the file system through an
`IFileSystem` that they are given, not through `File` or `Directory` directly;
[testing style](../docs/engineering/testing-style.md#2-filesystem-rule) names the exceptions.

When a rule fires:

1. **Fix the code.** The message nearly always says how.
2. **If the rule is wrong for valid code, say so** in your issue or pull request, with the rule id
   and a small example. The maintainer decides. The answer is a narrow exception for that one rule
   that names its reason.
3. **Do not silence the rule yourself.** A suppression of any kind (`#pragma warning disable`,
   `[SuppressMessage]`, `<NoWarn>`, a severity in `.editorconfig` or `.globalconfig`) needs the
   maintainer's approval and is named in the pull request description. `check-repository` compares
   the suppressions with a committed list, so one that is not recorded fails that check.

Two failures that are not analyzers:

- **The public API test.** A reviewed text file holds the public API of each package. A deliberate
  change updates `Core/PublicApi.approved.txt` in the unit tests of that package, in the same
  commit. An accidental change fails the tests.
- **A target that does not compile.** The packages target `net10.0` and `net11.0`. Code must build
  on every one of them.

## What slopwatch asks of you

Slopwatch is a .NET tool that [`dotnet-tools.json`](../.config/dotnet-tools.json) pins. It is a step
of the local check, and CI runs it on every code change. It looks for shortcuts that make a build or
a test pass without fixing the cause. Its rules include:

- an empty `catch` block (`SW003`);
- an arbitrary delay in a test (`SW004`);
- a warning that a project file switches off (`SW005`).

It applies to every change, whoever or whatever wrote it. If it flags your change, fix the cause it
names. Where the flagged code is right, such as cleanup after the outcome is already decided, the
code carries a comment `slopwatch-ignore: SW003 …` with a reason that says where the failure is
observed. That is a suppression, so it needs the maintainer's approval like any other.
[`docs/engineering/slop-review.md`](../docs/engineering/slop-review.md#suppression-policy) owns the
policy.

## Rules for every change

- **Generated code changes through the generator.** A file under `src/` that begins with
  `// Written by "dotnet tools/localstack-tool.cs -- update-catalog"` is never edited by hand.
  Change the generator or its input, then run `update-catalog`
  ([how](../docs/engineering/quality-gates.md#verify-the-pinned-aws-service-catalog)).
- **A behaviour change is proven.**
  [Testing style](../docs/engineering/testing-style.md#1-a-test-protects-the-product) says when the
  proof stays as a test, and has the conventions. No test is skipped, weakened or deleted to make
  the tests pass.
- **A change that a consumer can see** updates the guide or README section that describes it, and
  adds an entry under `[Unreleased]` in `CHANGELOG.md`, in the same pull request.
- **Follow the code around your change.** [Coding style](../docs/engineering/coding-style.md) has
  the rules for hand-written code.
- **Keep scratch files** in a folder outside the checkout.

## Commits

- Use [Conventional Commits](https://www.conventionalcommits.org/): `feat`, `fix`, `perf`, `docs`,
  `test`, `refactor`, `build`, `ci` or `chore`. For example:
  `fix: keep the region of the AWS configuration when Region is blank`.
- Commit messages and pull request descriptions carry no AI-attribution trailers: no co-author line
  for a tool, no session link, no "generated with" note.
- Never put `[skip ci]` in a commit. The `CI result` check would not report, and the pull request
  could not merge.

## License and conduct

By submitting a pull request, you agree to license your contribution under the
[MIT License](../LICENSE), the same terms as the rest of the project. There is no separate CLA.
Everyone who takes part follows the [Code of Conduct](CODE_OF_CONDUCT.md). Contributors appear on
the
[Contributors](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/graphs/contributors)
page, and the release notes name significant contributions.

## Rules of this repository

- **A test from a published release stays.** Ask the maintainer when you think one should go.
- Text files have LF line endings on every operating system. In a clone from before `.gitattributes` existed,
  commit or stash your work, then run `git rm --cached -r . -q && git reset --hard` once.

### CDK tooling and bootstrap template

`tools/cdk/package.json` owns the exact AWS CDK CLI version; its npm lockfile
records the corresponding package integrity. To install it and make `cdk`
available to integration-test child processes on macOS or Linux:

```bash
npm ci --prefix tools/cdk --ignore-scripts
export PATH="$PWD/tools/cdk/node_modules/.bin:$PATH"
dotnet tools/localstack-tool.cs -- check-cdk-template
```

On Windows PowerShell, after `npm ci`, add the same directory to `PATH` with
`$env:PATH = "$(Join-Path (Get-Location) 'tools/cdk/node_modules/.bin')$([IO.Path]::PathSeparator)$env:PATH"`.
The check compares the embedded template byte-for-byte with the installed
package's upstream template, without accessing AWS. CI performs the same check.

When deliberately updating the CDK CLI, run
`npm install --prefix tools/cdk --save-exact aws-cdk@<version>`, copy
`tools/cdk/node_modules/aws-cdk/lib/api/bootstrap/bootstrap-template.yaml` to
`src/Aspire.Hosting.LocalStack/Aws/Cdk/cdk-bootstrap.template`, review both changes,
and rerun the check above.
