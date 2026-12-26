using Amazon.Runtime.CredentialManagement;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Pins that the session keeps a developer's own AWS profile files out of every scenario. A failure names the variable
/// and the defect and never prints a path: a path can name a real account directory.
/// </summary>
/// <remarks>
/// Shares the ambient-identity constraint, because that scenario group replaces both variables for its own duration.
/// </remarks>
[NotInParallel("ambient-identity")]
public sealed class AwsProfileIsolationTests
{
    [Test]
    [Arguments(AwsProfileIsolation.CredentialsFileVariable)]
    [Arguments(AwsProfileIsolation.ConfigFileVariable)]
    public async Task Session_Should_Pin_The_Profile_File_To_An_Empty_File_In_Its_Own_Directory(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable) ?? string.Empty;

        await Assert.That(path).IsNotEmpty().Because($"{variable} is unset, so the SDK would read the developer's own profile file");
        await Assert.That(File.Exists(path)).IsTrue().Because($"{variable} does not name an existing file");
        await Assert.That(File.Exists(path) ? new FileInfo(path).Length : 0L).IsEqualTo(0L)
            .Because($"{variable} points at a non-empty file, which may hold a developer's profile");
        await Assert.That(IsDirectlyInSessionDirectory(path)).IsTrue()
            .Because($"{variable} points outside the directory this test session owns");
    }

    [Test]
    public async Task Session_Should_Select_The_Empty_Credentials_File_As_The_SDK_Profiles_Location()
    {
        var selected = string.Equals(AWSConfigs.AWSProfilesLocation, AwsProfileIsolation.CredentialsFile, StringComparison.Ordinal);

        await Assert.That(selected).IsTrue()
            .Because("AWSConfigs.AWSProfilesLocation is not the empty credentials file of this test session");
    }

    [Test]
    public async Task Sdk_Should_See_No_Profile_That_The_AWS_Integration_Could_Validate_Against_STS()
    {
        var profiles = new CredentialProfileStoreChain().ListProfiles();

        await Assert.That(profiles.Count).IsEqualTo(0)
            .Because("the SDK lists a profile, and the AWS integration validates the default profile against the real STS endpoint");
    }

    private static bool IsDirectlyInSessionDirectory(string path) =>
        AwsProfileIsolation.DirectoryPath is { } directory
        && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.Ordinal);
}
