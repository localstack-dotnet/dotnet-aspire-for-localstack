namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Raised when no usable Bicep compiler (standalone <c>bicep</c> or an already-installed Azure CLI Bicep compiler)
/// is available for an adopted Bicep resource before deployment starts.
/// </summary>
internal sealed class AzureBicepCompilerUnavailableException : DistributedApplicationException
{
    public AzureBicepCompilerUnavailableException()
    {
        SanitizedReason = "Bicep compiler prerequisite is missing or unavailable";
    }

    public AzureBicepCompilerUnavailableException(string message)
        : base(message)
    {
        SanitizedReason = message;
    }

    public AzureBicepCompilerUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
        SanitizedReason = message;
    }

    internal AzureBicepCompilerUnavailableException(string resourceName, string backendDisplayName, string detail)
        : base($"Cannot deploy '{resourceName}' on {backendDisplayName}: {detail}")
    {
        SanitizedReason = detail;
    }

    internal string SanitizedReason { get; }
}
