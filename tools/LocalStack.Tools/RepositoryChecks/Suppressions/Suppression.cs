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

/// <summary>The ways to suppress a diagnostic, as the ledger names them.</summary>
internal static class SuppressionChannels
{
    internal const string Pragma = "pragma";
    internal const string Nullable = "nullable";
    internal const string SuppressMessage = "suppress-message";
    internal const string SlopwatchSuppress = "slopwatch-suppress";
    internal const string SlopwatchIgnore = "slopwatch-ignore";
    internal const string SlopwatchBaseline = "slopwatch-baseline";
    internal const string GeneratedCode = "generated-code";
    internal const string EditorConfig = "editorconfig";
    internal const string GlobalConfig = "globalconfig";
    internal const string WarningList = "warning-list";
    internal const string BuildSwitch = "build-switch";
    internal const string DuplicateSection = "duplicate-section";
    internal const string UnmatchedSection = "unmatched-section";
    internal const string SecondChannel = "second-channel";
}
