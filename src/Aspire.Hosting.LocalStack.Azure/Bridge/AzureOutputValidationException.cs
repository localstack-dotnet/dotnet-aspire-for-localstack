namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Raised when local ARM transport, redirect handling, or deployment output validation rejects an unsafe
/// or invalid local Azure endpoint before any output is published.
/// </summary>
internal sealed class AzureOutputValidationException : DistributedApplicationException
{
    public AzureOutputValidationException()
    {
        SanitizedReason = "ARM output validation failed";
    }

    public AzureOutputValidationException(string sanitizedReason)
        : base(sanitizedReason)
    {
        SanitizedReason = sanitizedReason;
    }

    public AzureOutputValidationException(string sanitizedReason, Exception innerException)
        : base(sanitizedReason, innerException)
    {
        SanitizedReason = sanitizedReason;
    }

    internal string SanitizedReason { get; }
}
