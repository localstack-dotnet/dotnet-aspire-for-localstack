using Amazon;
using Amazon.Runtime;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Internal;

[NotInParallel("AwsSdkCredentialsGenerators")]
public class LocalStackCdkCredentialsOverrideTests
{
    [Test]
    [Arguments(null)]
    [Arguments("local-session")]
    public async Task Apply_Should_Install_Generator_Returning_LocalStack_Credentials(string? token)
    {
        var previous = AWSConfigs.AWSCredentialsGenerators;
        var state = TestDataBuilders.CreateIdentity(awsSessionToken: token);

        try
        {
            LocalStackCdkCredentialsOverride.Apply(state);

            var generators = AWSConfigs.AWSCredentialsGenerators;
            await Assert.That(generators).IsNotNull();
            await Assert.That(generators!).HasSingleItem();

            var credentials = generators[0]();
            await Assert.That(credentials.GetType())
                .IsEqualTo(token is null ? typeof(BasicAWSCredentials) : typeof(SessionAWSCredentials));
            var immutable = await credentials.GetCredentialsAsync();
            await Assert.That(immutable.AccessKey).IsEqualTo(state.AccessKeyId);
            await Assert.That(immutable.SecretKey).IsEqualTo(state.SecretAccessKey);
            await Assert.That(immutable.UseToken).IsEqualTo(token is not null);
            if (token is not null)
            {
                await Assert.That(immutable.Token).IsEqualTo(token);
            }
        }
        finally
        {
            AWSConfigs.AWSCredentialsGenerators = previous;
        }
    }
}
