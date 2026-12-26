namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Gives the test process, and so the in-process AppHost and every host process it starts, a competing synthetic
/// AWS identity: environment keys, a session token, a selected profile with its own keys, region and endpoint, and a
/// default profile. Disposing restores the previous environment. Use it only under the <c>ambient-identity</c> constraint
/// and only in scenarios without AWS provisioning: the AWS integration validates a visible profile against real STS.
/// </summary>
internal sealed class AmbientIdentity : IDisposable
{
    internal const string AccessKeyId = "AKIAMARKERAMBIENT0001";
    internal const string ProfileName = "marker";
    internal const string ProfileAccessKeyId = "AKIAMARKERPROFILE0001";
    internal const string DefaultProfileAccessKeyId = "AKIAMARKERDEFAULT0001";

    private readonly Dictionary<string, string?> _previous = [with(StringComparer.Ordinal)];
    private readonly DirectoryInfo _directory;

    private AmbientIdentity(DirectoryInfo directory) => _directory = directory;

    internal static async Task<AmbientIdentity> ApplyAsync(CancellationToken cancellationToken)
    {
        var ambient = new AmbientIdentity(Directory.CreateTempSubdirectory("ambient-identity-"));
        var credentials = Path.Combine(ambient._directory.FullName, "credentials");
        var config = Path.Combine(ambient._directory.FullName, "config");
        await File.WriteAllTextAsync(credentials, $"""
            [default]
            aws_access_key_id = {DefaultProfileAccessKeyId}
            aws_secret_access_key = synthetic-default-secret

            [{ProfileName}]
            aws_access_key_id = {ProfileAccessKeyId}
            aws_secret_access_key = synthetic-marker-secret
            """, cancellationToken);
        string[] profile = [$"[profile {ProfileName}]", "region = ap-south-1", "endpoint_url = http://127.0.0.1:1"];
        await File.WriteAllLinesAsync(config, profile, cancellationToken);
        ambient.Set("AWS_PROFILE", ProfileName);
        ambient.Set("AWS_ACCESS_KEY_ID", AccessKeyId);
        ambient.Set("AWS_SECRET_ACCESS_KEY", "synthetic-ambient-secret");
        ambient.Set("AWS_SESSION_TOKEN", "synthetic-ambient-session");
        ambient.Set("AWS_SHARED_CREDENTIALS_FILE", credentials);
        ambient.Set("AWS_CONFIG_FILE", config);
        return ambient;
    }

    public void Dispose()
    {
        foreach (var (name, value) in _previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        _directory.Delete(recursive: true);
    }

    private void Set(string name, string value)
    {
        _previous[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }
}
