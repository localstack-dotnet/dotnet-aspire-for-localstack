// Aspire marks its certificate methods as experimental. They are the only way to give a container the certificate that the machine trusts.
#pragma warning disable ASPIRECERTIFICATES001
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;

namespace Aspire.Hosting.LocalStack.Azure.Floci;

/// <summary>
/// Lets Floci Azure serve Aspire's developer certificate when this machine trusts one. .NET programs on Windows and macOS accept only
/// what the machine trusts. Without such a certificate Floci keeps its own.
/// </summary>
internal static class FlociAzureDeveloperCertificate
{
    internal static void Configure(IResourceBuilder<FlociAzureResource> floci) =>
        floci.WithHttpsCertificateConfiguration(context =>
        {
            if (HasContainerName(floci.Resource, context.ExecutionContext.Services))
            {
                context.EnvironmentVariables[FlociAzureConfigurationKeys.TlsCertificateFile] = context.CertificatePath;
                context.EnvironmentVariables[FlociAzureConfigurationKeys.TlsKeyFile] = context.KeyPath;
            }

            return Task.CompletedTask;
        });

    /// <summary>Whether Floci serves the developer certificate, so that every program on this machine trusts it.</summary>
    internal static bool IsUsed(FlociAzureResource floci, IServiceProvider services)
    {
        var choice = floci.Annotations.OfType<HttpsCertificateAnnotation>().LastOrDefault();
        return choice?.Certificate is null && HasContainerName(floci, services)
            && (choice?.UseDeveloperCertificate ?? services.GetRequiredService<IDeveloperCertificateService>().UseForHttps);
    }

    /// <summary>An older developer certificate has no name for a container, so apps in containers would refuse it.</summary>
    private static bool HasContainerName(FlociAzureResource floci, IServiceProvider services) =>
        floci.Annotations.OfType<HttpsCertificateAnnotation>().LastOrDefault()?.Certificate is not null
        || services.GetRequiredService<IDeveloperCertificateService>().SupportsContainerTrust;
}
#pragma warning restore ASPIRECERTIFICATES001
