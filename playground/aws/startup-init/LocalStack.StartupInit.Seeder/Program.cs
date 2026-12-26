using Amazon.SimpleEmail;
using Amazon.SimpleEmail.Model;

// Relies solely on auto-wired AWS_ENDPOINT_URL, AWS_REGION and AWS_* credential variables.
using var sesClient = new AmazonSimpleEmailServiceClient(new AmazonSimpleEmailServiceConfig { MaxErrorRetry = 0 });

if (args is ["--check", var checkEmail])
{
    var response = await sesClient.ListIdentitiesAsync(new ListIdentitiesRequest { IdentityType = IdentityType.EmailAddress })
        .ConfigureAwait(false);

    if (!response.Identities.Contains(checkEmail, StringComparer.Ordinal))
    {
        await Console.Error.WriteLineAsync($"Identity '{checkEmail}' was not found.").ConfigureAwait(false);
        return 1;
    }

    await Console.Out.WriteLineAsync($"Verified identity found: {checkEmail}").ConfigureAwait(false);
    return 0;
}

if (args is [var verifyEmail])
{
    await sesClient.VerifyEmailIdentityAsync(new VerifyEmailIdentityRequest { EmailAddress = verifyEmail })
        .ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"Verified identity created: {verifyEmail}").ConfigureAwait(false);
    return 0;
}

await Console.Error.WriteLineAsync("Usage: LocalStack.StartupInit.Seeder [--check] <email-address>").ConfigureAwait(false);
return 2;
