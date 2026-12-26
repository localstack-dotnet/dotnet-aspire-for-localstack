namespace LocalStack.Tools.RepositoryChecks;

/// <summary>A method under <c>tests/</c>.</summary>
/// <param name="File">The file it is in.</param>
/// <param name="Line">The 1-based line of its name.</param>
/// <param name="Name"><c>Class.Method</c>.</param>
/// <param name="IsTest">Whether it is a test. Another method can still skip the tests that run it.</param>
/// <param name="IsSwitchedOff">Whether it, or one of its argument rows, never runs.</param>
internal sealed record TestMethod(string File, int Line, string Name, bool IsTest, bool IsSwitchedOff);
