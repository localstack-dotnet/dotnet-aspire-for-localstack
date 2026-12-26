namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;

internal sealed record ProcessOutput(int ExitCode, string StandardOutput, string StandardError);
