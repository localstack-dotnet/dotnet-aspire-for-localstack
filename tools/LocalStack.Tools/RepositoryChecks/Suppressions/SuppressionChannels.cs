namespace LocalStack.Tools.RepositoryChecks.Suppressions;

/// <summary>The ways to suppress a diagnostic, as the ledger names them.</summary>
internal static class SuppressionChannels
{
    internal const string Pragma = "pragma";
    internal const string Nullable = "nullable";
    internal const string SuppressMessage = "suppress-message";
    internal const string SlopwatchSuppress = "slopwatch-suppress";
    internal const string SlopwatchIgnore = "slopwatch-ignore";
    internal const string CloneIgnore = "clone-ignore";
    internal const string SlopwatchBaseline = "slopwatch-baseline";
    internal const string GeneratedCode = "generated-code";
    internal const string EditorConfig = "editorconfig";
    internal const string WarningList = "warning-list";
    internal const string BuildSwitch = "build-switch";
    internal const string DuplicateSection = "duplicate-section";
    internal const string UnmatchedSection = "unmatched-section";
    internal const string SecondChannel = "second-channel";
}
