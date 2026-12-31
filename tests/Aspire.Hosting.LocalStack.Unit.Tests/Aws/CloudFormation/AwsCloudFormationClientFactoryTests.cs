using Amazon.Runtime;
using Aspire.Hosting.LocalStack.Aws.CloudFormation;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.CloudFormation;

public sealed class AwsCloudFormationClientFactoryTests
{
    [Test]
    public async Task Client_Uses_ServiceUrl_And_AuthenticationRegion_With_Static_Credentials()
    {
        var identity = new AwsEmulatorIdentity("eu-central-1", "synthetic-id", "synthetic-key", "synthetic-session");

        using var client = AwsCloudFormationClientFactory.Create(new Uri("http://127.0.0.1:45123"), identity);

        await Assert.That(client.Config.ServiceURL).IsEqualTo("http://127.0.0.1:45123/");
        await Assert.That(client.Config.AuthenticationRegion).IsEqualTo("eu-central-1");
        await Assert.That(client.Config.ProxyHost).IsNull();
        var credentials = await ExplicitCredentials(client).GetCredentialsAsync();
        await Assert.That(credentials.AccessKey).IsEqualTo("synthetic-id");
        await Assert.That(credentials.SecretKey).IsEqualTo("synthetic-key");
        await Assert.That(credentials.Token).IsEqualTo("synthetic-session");
    }

    [Test]
    public async Task Session_Token_Is_Optional()
    {
        var identity = new AwsEmulatorIdentity("us-east-1", "synthetic-id", "synthetic-key", SessionToken: null);

        using var client = AwsCloudFormationClientFactory.Create(new Uri("http://localhost:4566"), identity);

        await Assert.That(ExplicitCredentials(client)).IsTypeOf<BasicAWSCredentials>();
        var credentials = await ExplicitCredentials(client).GetCredentialsAsync();
        await Assert.That(credentials.UseToken).IsFalse();
    }

    /// <summary>Reads the credentials the client was constructed with.</summary>
    private static AWSCredentials ExplicitCredentials(AmazonServiceClient client) =>
        typeof(AmazonServiceClient).GetProperty("ExplicitAWSCredentials", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(client) as AWSCredentials
        ?? throw new InvalidOperationException("The client has no explicit credentials.");
}
