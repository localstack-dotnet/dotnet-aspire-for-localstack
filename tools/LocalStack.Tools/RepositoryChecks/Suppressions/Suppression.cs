namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>
/// One place where the repository lowers, silences or switches off a diagnostic: the channel it uses, the file that
/// declares it, the scope it has beyond that file (a section glob, an MSBuild condition, or the file a Slopwatch
/// baseline entry names), the rule or setting, and its value. Scope and value are empty where a channel has none.
/// </summary>
internal sealed record Suppression(string Channel, string File, int Line, string Scope, string Rule, string Value)
{
    /// <summary>The ledger line. It carries no line number, so that an edit around a suppression does not move the ledger.</summary>
    internal string Entry =>
        $"{Channel} {File}{(Scope.Length > 0 ? $" [{Scope}]" : string.Empty)} {Rule}{(Value.Length > 0 ? $" = {Value}" : string.Empty)}";
}
