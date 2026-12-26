using Amazon.Runtime;
using Amazon.Runtime.Credentials;
using Amazon.Runtime.Endpoints;
using Amazon.S3;
using Amazon.S3.Model;
using Aspire.Hosting.LocalStack.Integration.Probe;
using Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;
using LocalStack.Client.Extensions;

// A workload for connection-style scenarios. It reports the identity a service client resolves from its environment,
// without calling AWS, and round-trips one S3 object through two clients: a plain AWS SDK client (/s3-roundtrip) and
// the client that LocalStack.Client creates (/client-roundtrip). A round trip sends nothing unless its client provably
// reaches the emulator endpoint that the caller names in the `emulator` query value. The scenario reads that endpoint
// from the AppHost, so the settings under test never vouch for themselves. The probe never returns a secret key or a
// session token.
// Its own process gets the egress guard first, so even a client built before anything else cannot reach past the emulator.
EmulatorEgressGuard.Install();

if (args is [EgressGuardCheck.Argument])
{
    Environment.ExitCode = await EgressGuardCheck.RunAsync().ConfigureAwait(false);
    return;
}

if (args is ["--profile-check", var reportPath, .. var aliases])
{
    await ProfileIdentityCheck.WriteReportAsync(reportPath, aliases.SingleOrDefault()).ConfigureAwait(false);
    return;
}

if (args is [SesIdentityCommand.VerifyArgument, var verifyEmail])
{
    Environment.ExitCode = await SesIdentityCommand.VerifyAsync(verifyEmail, CancellationToken.None).ConfigureAwait(false);
    return;
}

if (args is [SesIdentityCommand.CheckArgument, var checkEmail])
{
    Environment.ExitCode = await SesIdentityCommand.CheckAsync(checkEmail, CancellationToken.None).ConfigureAwait(false);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLocalStack(builder.Configuration);
builder.Services.AddAwsService<IAmazonS3>();
var app = builder.Build();

app.MapGet("/identity", async () =>
{
    var resolved = await DefaultAWSCredentialsIdentityResolver.GetCredentialsAsync().ConfigureAwait(false);
    var credentials = await resolved.GetCredentialsAsync().ConfigureAwait(false);
    return Results.Json(new IdentityReport(
        credentials.AccessKey,
        credentials.UseToken,
        FallbackRegionFactory.GetRegionEndpoint()?.SystemName,
        new AmazonS3Config().ServiceURL));
});

app.MapGet("/s3-roundtrip", async (string? emulator, CancellationToken cancellationToken) =>
{
    // Path-style addressing: an emulator endpoint has no per-bucket host names. Do not read the config's ServiceURL
    // before the client exists: the constructor's region probe would then clear it and target the real cloud.
    using var client = new AmazonS3Client(new AmazonS3Config { ForcePathStyle = true, MaxErrorRetry = 0 });
    return await GuardedRoundTripAsync(client, emulator, cancellationToken).ConfigureAwait(false);
});

// In LocalStack.Client's proxy mode, the SDK sends to the configured standard endpoint, whatever it names, and to the
// regional AWS host when none is set. LocalStack.Client configures its proxy in both cases, so the guard checks the first
// hop and any service URL.
app.MapGet("/client-roundtrip", async (IAmazonS3 client, string? emulator, CancellationToken cancellationToken) =>
    await GuardedRoundTripAsync(client, emulator, cancellationToken).ConfigureAwait(false));

await app.RunAsync().ConfigureAwait(false);

static async Task<IResult> GuardedRoundTripAsync(IAmazonS3 client, string? emulator, CancellationToken cancellationToken)
{
    var bucket = S3RoundTrip.NewBucketName();
    var endpoint = EmulatorEndpointGuard.ExpectedEmulator(emulator);
    var problem = EmulatorEndpointGuard.FindProblem(
        client.Config,
        new ServiceOperationEndpointParameters(new PutBucketRequest { BucketName = bucket }),
        endpoint);

    if (problem is not null || endpoint is null)
    {
        return Results.Conflict(problem);
    }

    using var registration = EmulatorEgressGuard.Allow(endpoint);
    var roundTrip = await S3RoundTrip.RunAsync(client, bucket, cancellationToken).ConfigureAwait(false);
    return Results.Json(roundTrip);
}
