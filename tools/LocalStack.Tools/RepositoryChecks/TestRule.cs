using Microsoft.CodeAnalysis;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>A rule for tests: its name in the committed list, the places that break it, and what to write instead.</summary>
internal sealed record TestRule(string Name, Func<SyntaxNode, IEnumerable<SyntaxNode>> Places, string Reason);
