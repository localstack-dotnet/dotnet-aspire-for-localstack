using System.Reflection;
using Aspire.Hosting.Dotnet;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>Adds the connection-style probe as a .NET project or as a plain executable.</summary>
internal static class ProbeWorkload
{
    internal const string IdentityPath = "/identity";
    internal const string RoundTripPath = "/s3-roundtrip";
    internal const string ClientRoundTripPath = "/client-roundtrip";
    internal const string RoundTripContent = "connection-style-roundtrip";

    /// <summary>The query key that names the emulator endpoint a round trip must prove its client reaches before it sends.</summary>
    internal const string EmulatorQueryKey = "emulator";

    /// <summary>The built probe assembly, which <c>dotnet</c> runs.</summary>
    internal static string AssemblyPath => Metadata("ProbeAssemblyPath");

    /// <summary>The request for a round trip, naming the endpoint the AppHost allocated for the probe's consumer.</summary>
    internal static Uri RoundTripRequest(string path, Uri emulator) =>
        new($"{path}?{EmulatorQueryKey}={Uri.EscapeDataString(emulator.ToString())}", UriKind.Relative);

    private static string Metadata(string key) =>
        typeof(ProbeWorkload).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == key).Value
        ?? throw new InvalidOperationException($"The test assembly has no {key}.");

    /// <summary>Adds the probe the way an AppHost adds a .NET project.</summary>
    internal static IResourceBuilder<DotnetProjectResource> AddProbeProject(this IDistributedApplicationBuilder builder, string name) =>
        builder.AddDotnetProject(name, Metadata("ProbeProjectPath")).WithHttpEndpoint().WithHttpHealthCheck(IdentityPath);

    /// <summary>Adds the probe as a one-shot .NET project that verifies an SES v1 email identity.</summary>
    internal static IResourceBuilder<DotnetProjectResource> AddProbeSeederProject(
        this IDistributedApplicationBuilder builder, string name, string emailAddress) =>
        builder.AddDotnetProject(name, Metadata("ProbeProjectPath")).WithArgs("--verify-ses-identity", emailAddress);

    /// <summary>Adds the probe as a one-shot .NET project that checks whether an SES v1 email identity exists.</summary>
    internal static IResourceBuilder<DotnetProjectResource> AddProbeIdentityCheckProject(
        this IDistributedApplicationBuilder builder, string name, string emailAddress) =>
        builder.AddDotnetProject(name, Metadata("ProbeProjectPath")).WithArgs("--check-ses-identity", emailAddress);

    /// <summary>Runs the built probe through <c>dotnet</c>, so Aspire sees an executable, as it sees a JavaScript or Python app.</summary>
    internal static IResourceBuilder<ExecutableResource> AddProbeExecutable(this IDistributedApplicationBuilder builder, string name)
    {
        var assembly = AssemblyPath;
        return builder.AddExecutable(name, "dotnet", Path.GetDirectoryName(assembly)!, assembly)
            .WithHttpEndpoint(env: "ASPNETCORE_HTTP_PORTS").WithHttpHealthCheck(IdentityPath);
    }
}

/// <summary>What the probe's default AWS SDK chain resolved.</summary>
internal sealed record ProbeIdentity(string AccessKeyId, bool HasSessionToken, string? Region, string? ServiceUrl);

/// <summary>The probe's S3 round trip.</summary>
internal sealed record ProbeRoundTrip(string Bucket, string Content, bool BucketExists);
