namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// The package stopped a deployment. The message is written for the log of the AppHost: it says why, and holds nothing that the emulator sent
/// except an address.
/// </summary>
internal sealed class AzureDeploymentRejectedException : DistributedApplicationException
{
    public AzureDeploymentRejectedException()
    {
    }

    public AzureDeploymentRejectedException(string message)
        : base(message)
    {
    }

    public AzureDeploymentRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
