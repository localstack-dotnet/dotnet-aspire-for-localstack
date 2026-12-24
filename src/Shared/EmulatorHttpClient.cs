using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>The one HTTP client of a package that asks its emulators. It gives up after five seconds, and does not log each request.</summary>
internal static class EmulatorHttpClient
{
    internal static void Add(IServiceCollection services, string name)
    {
        if (services.Any(static descriptor => descriptor.ServiceType == typeof(Marker)))
        {
            return;
        }

        services.AddSingleton(new Marker());
        services.AddHttpClient(name, static client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddLogging(logging =>
        {
            logging.AddFilter($"System.Net.Http.HttpClient.{name}.ClientHandler", LogLevel.Warning);
            logging.AddFilter($"System.Net.Http.HttpClient.{name}.LogicalHandler", LogLevel.Warning);
        });
    }

    private sealed class Marker;
}
