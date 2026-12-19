namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

internal sealed record AwsAutoWireContext(IDistributedApplicationBuilder Builder, IAwsEmulatorBackend Emulator);
