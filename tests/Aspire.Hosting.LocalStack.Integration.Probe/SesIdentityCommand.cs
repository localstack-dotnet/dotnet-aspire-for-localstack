using Amazon.SimpleEmail;
using Amazon.SimpleEmail.Model;
using Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

namespace Aspire.Hosting.LocalStack.Integration.Probe;

/// <summary>Verifies or checks an SES v1 email identity using only the environment supplied to the process.</summary>
internal static class SesIdentityCommand
{
    internal const string VerifyArgument = "--verify-ses-identity";
    internal const string CheckArgument = "--check-ses-identity";

    internal static async Task<int> VerifyAsync(string emailAddress, CancellationToken cancellationToken)
    {
        using var allowed = AllowConfiguredEndpoint();
        using var client = new AmazonSimpleEmailServiceClient(new AmazonSimpleEmailServiceConfig { MaxErrorRetry = 0 });
        await client.VerifyEmailIdentityAsync(new VerifyEmailIdentityRequest { EmailAddress = emailAddress }, cancellationToken)
            .ConfigureAwait(false);
        await Console.Out.WriteLineAsync($"verified:{emailAddress}".AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    internal static async Task<int> CheckAsync(string emailAddress, CancellationToken cancellationToken)
    {
        using var allowed = AllowConfiguredEndpoint();
        using var client = new AmazonSimpleEmailServiceClient(new AmazonSimpleEmailServiceConfig { MaxErrorRetry = 0 });
        var response = await client.ListIdentitiesAsync(
            new ListIdentitiesRequest { IdentityType = IdentityType.EmailAddress },
            cancellationToken).ConfigureAwait(false);

        if (response.Identities.Contains(emailAddress, StringComparer.Ordinal))
        {
            await Console.Out.WriteLineAsync($"found:{emailAddress}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        await Console.Error.WriteLineAsync($"missing:{emailAddress};found=[{string.Join(',', response.Identities)}]"
            .AsMemory(), cancellationToken).ConfigureAwait(false);
        return 3;
    }

    private static IDisposable? AllowConfiguredEndpoint()
    {
        var configured = Environment.GetEnvironmentVariable("AWS_ENDPOINT_URL");
        return Uri.TryCreate(configured, UriKind.Absolute, out var endpoint) ? EmulatorEgressGuard.Allow(endpoint) : null;
    }
}
