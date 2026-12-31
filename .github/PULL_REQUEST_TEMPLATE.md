<!--
Thank you for contributing to .NET Aspire LocalStack integration!
Please fill out this template to help us review your pull request.
-->

## 📝 Description

**What does this PR do?**
Provide a clear and concise description of the changes.

**Related Issue(s):**

- Fixes #(issue number)
- Closes #(issue number)
- Related to #(issue number)

## 🔄 Type of Change

- [ ] 🐛 Bug fix (non-breaking change that fixes an issue)
- [ ] ✨ New feature (non-breaking change that adds functionality)
- [ ] 💥 Breaking change (fix or feature that would cause existing functionality to not work as expected)
- [ ] 📚 Documentation update
- [ ] 🧹 Code cleanup/refactoring
- [ ] ⚡ Performance improvement
- [ ] 🧪 Test improvements

## 🎯 Product

- Row of the [feature table](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/blob/master/docs/feature-table.md) this serves, or "none" and why:
- [ ] The public API is unchanged, or the change is deliberate and described below
- [ ] With the emulator on, no caller can silently reach the real cloud

## 🧪 Testing

**How has this been tested?**

Say what you ran and what you did not run.

**New tests:**
Name each new test and the defect that only it catches, or write "none" and how the change was proven.
See [testing style](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/blob/master/docs/engineering/testing-style.md#1-a-test-protects-the-product).

**Removed, shortened or skipped tests:**
Write "none", or name each test, the defect it caught, and what catches that defect now. A test from a published release also needs the maintainer's approval.

**Test Environment:**

- Emulator and version (LocalStack or Floci):
- .NET Aspire Version:
- .NET Versions Tested:
- Operating Systems:

## 📚 Documentation

- [ ] Code is self-documenting with clear naming
- [ ] XML documentation comments added/updated
- [ ] README.md updated (if needed)
- [ ] Playground examples updated (if needed)
- [ ] Breaking changes documented

## ✅ Code Quality Checklist

- [ ] Code follows project coding standards
- [ ] No new analyzer warnings introduced
- [ ] The tests of the changed code pass, and "Testing" above says which ones I ran and which I could not run
- [ ] No merge conflicts
- [ ] Branch is up to date with target branch
- [ ] Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/)

## 🔍 Additional Notes

**Breaking Changes:**
If this is a breaking change, describe the impact and migration path for users.

**Performance Impact:**
Describe any performance implications of these changes.

**Dependencies:**
List any new dependencies or version changes.

## 🎯 Reviewer Focus Areas

**Please pay special attention to:**

- [ ] Security implications
- [ ] Performance impact
- [ ] Breaking changes
- [ ] Tests and checks: first which new one can go, then a real defect that nothing catches
- [ ] Documentation completeness
- [ ] Aspire integration patterns
- [ ] LocalStack compatibility

## 📸 Screenshots/Examples

If applicable, add screenshots or code examples showing the changes in action.

```csharp
// Example usage in AppHost
var builder = DistributedApplication.CreateBuilder(args);

var localstack = builder.AddLocalStack();
// Your new feature usage here

builder.Build().Run();
```

---

By submitting this pull request, I confirm that:

- [ ] I have read and agree to the project's [Code of Conduct](CODE_OF_CONDUCT.md)
- [ ] I have read the [contribution licensing terms](CONTRIBUTING.md) (inbound=outbound MIT, no CLA to sign)
- [ ] My contribution is licensed under the same terms as the project (MIT License)
