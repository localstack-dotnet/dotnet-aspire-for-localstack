using Aspire.Hosting.LocalStack.Aws;

namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

internal static class TestDataBuilders
{
    public static IAWSSDKConfig CreateMockAWSConfig(string regionName = "us-west-2")
    {
        var mockConfig = Substitute.For<IAWSSDKConfig>();
        mockConfig.Region.Returns(Amazon.RegionEndpoint.GetBySystemName(regionName));
        return mockConfig;
    }

    public static LocalStackHostingOptions CreateHostingOptions(
        bool enabled = true,
        string regionName = "us-east-1",
        string awsAccessKeyId = "test-key",
        string awsAccessKey = "test-secret",
        string? awsSessionToken = "test-token")
        => new()
        {
            Enabled = enabled,
            Region = regionName,
            AccessKeyId = awsAccessKeyId,
            SecretAccessKey = awsAccessKey,
            SessionToken = awsSessionToken,
        };

    public static AwsEmulatorIdentity CreateIdentity(
        string regionName = "us-east-1",
        string awsAccessKeyId = "test-key",
        string awsAccessKey = "test-secret",
        string? awsSessionToken = "test-token")
        => new(regionName, awsAccessKeyId, awsAccessKey, awsSessionToken);

    /// <summary>
    /// Gets a real project file path for testing project functionality.
    /// Uses the test project itself as a valid project file.
    /// </summary>
    public static string GetTestProjectPath([CallerFilePath] string callerFile = "")
    {
        ArgumentNullException.ThrowIfNull(callerFile);

        var dir = Path.GetDirectoryName(callerFile)!;

        while (dir is not null)
        {
            var hit = Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly)
                .FirstOrDefault();
            if (hit is not null)
            {
                return Path.GetFullPath(hit);
            }

            dir = Path.GetDirectoryName(dir); // climb one level
        }

        throw new FileNotFoundException($"Could not locate a *.csproj file above {callerFile}");
    }
}
