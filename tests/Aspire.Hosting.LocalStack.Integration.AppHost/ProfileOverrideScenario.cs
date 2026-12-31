using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Integration.AppHost;

/// <summary>Runs the profile check in an AppHost with a test-owned ambient AWS identity.</summary>
internal static class ProfileOverrideScenario
{
    internal static async Task<int> RunAsync(string probePath, string reportPath, string? alias)
    {
        if (Environment.GetEnvironmentVariable("AWS_PROFILE") != "marker"
            || Environment.GetEnvironmentVariable(alias ?? "AWS__Profile") != "marker")
        {
            return 1;
        }

        var dotnet = Environment.ProcessPath ?? throw new InvalidOperationException("The .NET host path is not available.");
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { DisableDashboard = true });
        builder.Services.AddLogging(logging => logging.ClearProviders());
        // The identity check never calls AWS. The session-scoped emulator supplies connection settings without starting.
        builder.AddLocalStack("localstack", options => options.WithEnabled(true)).WithLegacyRuntime().WithExplicitStart();
        string[] probeArguments = alias is null ? [probePath, "--profile-check", reportPath] : [probePath, "--profile-check", reportPath, alias];
        var probe = builder.AddExecutable("profile-probe", dotnet, AppContext.BaseDirectory, probeArguments);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            await app.StartAsync(timeout.Token).ConfigureAwait(false);
            var notification = await app.ResourceNotifications.WaitForResourceAsync(probe.Resource.Name,
                update => update.Snapshot.ExitCode.HasValue || update.Snapshot.State?.Text == KnownResourceStates.FailedToStart,
                timeout.Token).ConfigureAwait(false);
            return notification.Snapshot.ExitCode ?? 2;
        }
    }
}
