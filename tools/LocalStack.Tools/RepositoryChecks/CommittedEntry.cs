namespace LocalStack.Tools.RepositoryChecks;

/// <summary>One entry of a <see cref="CommittedList"/> with its 1-based line.</summary>
internal sealed record CommittedEntry(int Line, IReadOnlyList<string> Fields);
