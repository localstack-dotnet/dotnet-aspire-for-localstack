# Contributing to .NET Aspire Integrations for LocalStack

🎉 **Thank you for your interest in contributing to .NET Aspire LocalStack integration!**

We welcome contributions of all kinds - from bug reports and feature requests to code improvements and documentation updates. This guide will help you get started and ensure your contributions have the best chance of being accepted.

## 📋 Quick Reference

- 🐛 **Found a bug?** → [Create an Issue](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/new)
- 💡 **Have an idea?** → [Start a Discussion](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions)
- ❓ **Need help?** → [Q&A Discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/q-a)
- 🚨 **Security issue?** → See our [Security Policy](SECURITY.md)
- 🔧 **Ready to code?** → [Submit a Pull Request](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/compare)

## 🤝 Code of Conduct

This project follows the [Contributor Covenant Code of Conduct](CODE_OF_CONDUCT.md). By participating, you're expected to uphold this code. Please report unacceptable behavior to [localstack.dotnet@gmail.com](mailto:localstack.dotnet@gmail.com).

## 📝 Contribution Licensing

**Important**: There is no separate CLA to sign. This project is inbound=outbound: by submitting a pull request, you agree to license your contribution under the same [MIT License](../LICENSE) that covers the project.

## 🚀 Getting Started

### Prerequisites

- Install the [.NET SDK](https://dotnet.microsoft.com/download) selected by the repository's `global.json` and the SDK selected by `tests/compatibility/LocalStack.Consumer/global.json` for the consumer check and older test target.
- For the integration tests only: [Docker](https://docs.docker.com/get-docker/) (LocalStack container), plus [Node.js](https://nodejs.org/) and the pinned [AWS CDK CLI](https://docs.aws.amazon.com/cdk/v2/guide/cli.html) for the CDK playground AppHost. See [CDK tooling](#cdk-tooling-and-bootstrap-template).
- [Git](https://git-scm.com/downloads)
- IDE: [Visual Studio](https://visualstudio.microsoft.com/), [Rider](https://www.jetbrains.com/rider/), or [VS Code](https://code.visualstudio.com/)

### Development Environment Setup

1. **Fork and Clone**

   ```bash
   # Fork the repository on GitHub, then clone your fork
   git clone https://github.com/YOUR-USERNAME/dotnet-aspire-for-localstack.git
   cd dotnet-aspire-for-localstack

   # Add upstream remote
   git remote add upstream https://github.com/localstack-dotnet/dotnet-aspire-for-localstack.git
   ```

2. **Build the Project**

   ```bash
   # Restore the repository's local tools and solution dependencies
   dotnet tool restore
   dotnet restore

   # Build solution
   dotnet build --configuration Release
   ```

   The repository uses LF line endings on every OS: `.gitattributes` checks text files out with LF and `.editorconfig` sets `end_of_line = lf`. The Release build enforces formatting, so a file with CRLF endings fails with `IDE0055`. If a clone made before `.gitattributes` existed still has CRLF files, commit or stash your work, then run `git rm --cached -r . -q && git reset --hard` once to check everything out again with LF.

   The AppHost package acquires its matching Aspire CLI through `DnxPinned`; a separate CLI installation is not required to build the solution.

3. **Run Tests**

   This project uses [TUnit](https://tunit.dev/) on Microsoft.Testing.Platform as its testing framework, so test options go after a `--` separator and the VSTest `--filter` option is not available.

   ```bash
   # Run the unit tests - the default for contributors, no Docker required
   dotnet test --project tests/Aspire.Hosting.LocalStack.Unit.Tests/Aspire.Hosting.LocalStack.Unit.Tests.csproj

   # Run a single test class
   dotnet test --project tests/Aspire.Hosting.LocalStack.Unit.Tests/Aspire.Hosting.LocalStack.Unit.Tests.csproj -- --treenode-filter "/*/*/LocalStackHealthCheckTests/*"

   # Run every test project, including the integration tests (needs Docker and the AWS CDK CLI)
   dotnet test
   ```

   The integration tests run without real AWS credentials. The session starts with empty
   `AWS_SHARED_CREDENTIALS_FILE` and `AWS_CONFIG_FILE` files to keep your `~/.aws`
   profiles out of the run. Connection-style scenarios that need a profile temporarily
   use synthetic profiles. An in-process guard checks AWS SDK traffic before it is sent.

   See [quality gates](../docs/engineering/quality-gates.md#keep-integration-tests-off-real-aws) for the guard's scope.

### CDK tooling and bootstrap template

`tools/cdk/package.json` owns the exact AWS CDK CLI version; its npm lockfile
records the corresponding package integrity. To install it and make `cdk`
available to integration-test child processes on macOS or Linux:

```bash
npm ci --prefix tools/cdk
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

## 🐛 Reporting Issues

### Before Creating an Issue

1. **Search existing issues** to avoid duplicates
2. **Check [Discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions)** - your question might already be answered
3. **Verify the issue** occurs with LocalStack integration in Aspire
4. **Test with latest version** when possible

### Creating a Bug Report

Use our [Issue Template](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/issues/new) which will guide you through providing:

- **Environment details** (LocalStack version, .NET Aspire version, .NET version, OS)
- **Minimal reproduction** case with Aspire AppHost
- **Expected vs actual** behavior
- **Configuration** and error messages

## 💡 Suggesting Features

We love new ideas! Here's how to suggest features:

1. **Check [existing discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/ideas)** for similar requests
2. **Start a [Discussion](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/new?category=ideas)** to gauge community interest
3. **Create an issue** if there's positive feedback and clear requirements

## 🔧 Contributing Code

### Before You Start

1. **Discuss significant changes** in [Discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions) first
2. **Check for existing work** - someone might already be working on it
3. **Create an issue** if one doesn't exist (for tracking)

### Pull Request Process

1. **Create a feature branch**

   ```bash
   git checkout -b feature/your-feature-name
   # or
   git checkout -b fix/issue-number-description
   ```

2. **Make your changes**
   - Follow existing code style and conventions
   - Add a test when it catches a defect that nothing else catches ([testing style](../docs/engineering/testing-style.md#1-a-test-protects-the-product))
   - Update documentation as needed
   - Ensure all analyzers pass without warnings

3. **Test thoroughly**

   ```bash
   # Unit tests - no Docker required
   dotnet test --project tests/Aspire.Hosting.LocalStack.Unit.Tests/Aspire.Hosting.LocalStack.Unit.Tests.csproj

   # Every test project, including the integration tests (needs Docker and the AWS CDK CLI)
   dotnet test
   ```

4. **Commit with conventional commits**

   ```bash
   git commit -m "feat: add support for XYZ service"
   git commit -m "fix: resolve timeout issue in DynamoDB client"
   git commit -m "docs: update installation guide"
   ```

5. **Submit the Pull Request**
   - Use our [PR Template](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/compare)
   - Provide clear description of changes
   - Link related issues

### Code Quality Standards

- ✅ **Follow existing patterns** and architectural decisions
- ✅ **Prove your change**, and keep only the tests that protect the product
- ✅ **Add XML documentation** for public APIs
- ✅ **No analyzer warnings** - we treat warnings as errors
- ✅ **Maintain backward compatibility** (unless it's a breaking change PR)
- ✅ **Performance considerations** - avoid introducing regressions

### Testing Guidelines

We have multiple test types:

- **Unit Tests** - Fast, isolated, no external dependencies (using TUnit)
- **Integration Tests** - Test AWS Aspire integration

When adding tests:

- Place them in the appropriate test project
- Follow existing naming conventions
- Name the defect each new test catches
- Extend an existing test before writing a new one
- Create unit-test AppHost builders with `TestApplicationBuilder.CreateBuilder`, never `DistributedApplication.CreateBuilder` (the analyzer bans it in the unit test project). The helper drops environment-variable configuration, so a developer's `LOCALSTACK_AUTH_TOKEN` or `LocalStack__*` values cannot change a test's outcome

## 📚 Documentation

- **Code comments** - Explain the "why", not the "what"
- **XML documentation** - Required for all public APIs
- **README updates** - For feature additions or breaking changes
- **CHANGELOG** - Add entries for user-facing changes

## 🔍 Review Process

1. **Automated checks** must pass (build, tests, code analysis)
2. **Maintainer review** - we aim to review within 48 hours
3. **Community feedback** - other contributors may provide input
4. **Iterative improvements** - address feedback promptly
5. **Final approval** and merge

## ❓ Getting Help

- **Questions about usage** → [Q&A Discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/q-a)
- **Ideas for features** → [Ideas Discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/ideas)
- **General discussion** → [General Discussions](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/general)
- **Show your work** → [Show and Tell](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/discussions/categories/show-and-tell)

## 🎉 Recognition

Contributors are recognized in:

- Our [Contributors](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/graphs/contributors) page
- Release notes for significant contributions
- Project documentation for major features

---

**By contributing to this project, you agree to abide by our [Code of Conduct](CODE_OF_CONDUCT.md) and understand that your contributions will be licensed under the MIT License.**

Thank you for making .NET Aspire LocalStack integration better! 🚀
