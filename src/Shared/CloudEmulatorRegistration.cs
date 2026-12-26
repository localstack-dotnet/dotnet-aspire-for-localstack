namespace Aspire.Hosting.LocalStack.Shared;

internal sealed class CloudEmulatorRegistration<T> where T : class, ICloudEmulator
{
    internal List<T> Emulators { get; } = [];

    internal bool ServicesRegistered { get; set; }
}
