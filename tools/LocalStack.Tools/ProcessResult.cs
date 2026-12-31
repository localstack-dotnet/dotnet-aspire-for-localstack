namespace LocalStack.Tools;

/// <summary>What a finished process left. The secret of the run is masked in both streams.</summary>
internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    internal string Output => StandardOutput + StandardError;
}
