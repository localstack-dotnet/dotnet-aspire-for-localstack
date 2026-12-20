namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>Thrown by <see cref="EmulatorEgressGuard"/> for an AWS SDK request that would leave the test emulators.</summary>
internal sealed class EgressBlockedException : InvalidOperationException
{
    public EgressBlockedException()
    {
    }

    public EgressBlockedException(string message)
        : base(message)
    {
    }

    public EgressBlockedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
