using Aspire.Hosting.LocalStack.Integration.AppHost;

if (args is ["--profile-overrides", var probePath, var reportPath, .. var aliases])
{
    Environment.ExitCode = await ProfileOverrideScenario.RunAsync(probePath, reportPath, aliases.SingleOrDefault()).ConfigureAwait(false);
    return;
}

var builder = DistributedApplication.CreateBuilder(args);

// Integration tests add their own resources before Aspire builds the application.
// The testing factory owns the built application and disposes it. Disposing it here as well would
// dispose the host on this thread when startup fails, while the test is still using the application.
await builder.Build().RunAsync().ConfigureAwait(false);
