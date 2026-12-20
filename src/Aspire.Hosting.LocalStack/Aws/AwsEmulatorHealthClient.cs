using Aspire.Hosting.LocalStack.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsEmulatorHealthClient
{
    internal const string ClientName = Constants.LocalStackHealthClientName;

    internal static void EnsureRegistered(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Each emulator has its own health check; the named client and its log filters are shared.
        if (services.Any(static descriptor => descriptor.ServiceType == typeof(RegistrationMarker)))
        {
            return;
        }

        services.AddSingleton(new RegistrationMarker());
        services.AddHttpClient(ClientName, client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddLogging(logging =>
        {
            logging.AddFilter($"System.Net.Http.HttpClient.{ClientName}.ClientHandler", LogLevel.Warning);
            logging.AddFilter($"System.Net.Http.HttpClient.{ClientName}.LogicalHandler", LogLevel.Warning);
        });
    }

    private sealed class RegistrationMarker;
}
