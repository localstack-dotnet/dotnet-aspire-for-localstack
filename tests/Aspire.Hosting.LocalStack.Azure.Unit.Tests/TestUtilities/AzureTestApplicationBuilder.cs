using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.TestUtilities;

internal static class AzureTestApplicationBuilder
{
    public static IDistributedApplicationBuilder CreateBuilder(string[] args)
    {
#pragma warning disable RS0030 // The one sanctioned call; every other unit test goes through this method.
        var builder = DistributedApplication.CreateBuilder(args);
#pragma warning restore RS0030
        var sources = builder.Configuration.Sources;
        for (var index = sources.Count - 1; index >= 0; index--)
        {
            if (sources[index] is EnvironmentVariablesConfigurationSource)
            {
                sources.RemoveAt(index);
            }
        }

        return builder;
    }

    public static IDistributedApplicationBuilder CreateRunBuilder() =>
        CreateBuilder(["--DcpPublisher:CliPath=model-only-dcp", "--DcpPublisher:DashboardPath=model-only-dashboard"]);

    public static IDistributedApplicationBuilder CreatePublishBuilder() =>
        CreateBuilder(["--AppHost:Operation=publish"]);

    public static async Task PublishBeforeStartAsync(DistributedApplication app)
    {
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        await app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeStartEvent(app.Services, model));
    }
}
