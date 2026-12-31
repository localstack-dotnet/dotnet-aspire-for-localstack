namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>Third-party images that scenarios run as workloads, each pinned by tag and digest.</summary>
internal static class TestImages
{
    internal const string AwsCliImage = "amazon/aws-cli";
    internal const string AwsCliTag = "2.32.0";
    internal const string AwsCliDigest = "bb82c6ce5c78cd8aad48d0003ab097c858cda14f9ce389c2345c50cce0104efd";
}
