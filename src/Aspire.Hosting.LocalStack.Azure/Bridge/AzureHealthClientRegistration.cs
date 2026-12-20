using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Registers a shared named <see cref="HttpClient"/> and log-noise filter once per client name for
/// Azure emulator health checks.
/// </summary>
internal static class AzureHealthClientRegistration
{
    internal static void EnsureRegistered(IServiceCollection services, string clientName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientName);

        var marker = services.SingleOrDefault(static descriptor => descriptor.ServiceType == typeof(RegisteredHealthClients));
        if (marker?.ImplementationInstance is not RegisteredHealthClients registered)
        {
            registered = new RegisteredHealthClients();
            services.AddSingleton(registered);
        }

        if (registered.ClientNames.Any(existing => string.Equals(existing, clientName, StringComparison.Ordinal)))
        {
            return;
        }

        registered.ClientNames.Add(clientName);

        services.AddHttpClient(clientName, static client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddLogging(logging =>
        {
            logging.AddFilter($"System.Net.Http.HttpClient.{clientName}.ClientHandler", LogLevel.Warning);
            logging.AddFilter($"System.Net.Http.HttpClient.{clientName}.LogicalHandler", LogLevel.Warning);
        });
    }

    private sealed class RegisteredHealthClients
    {
        internal List<string> ClientNames { get; } = [];
    }
}
