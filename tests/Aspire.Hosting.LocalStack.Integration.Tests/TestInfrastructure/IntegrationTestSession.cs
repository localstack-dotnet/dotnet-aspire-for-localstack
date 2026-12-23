namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal static class IntegrationTestSession
{
    private static (string Name, string? Value)[] _previousCertificateVariables = [];

    [Before(TestSession)]
    public static void DisableDeveloperCertificates()
    {
        // Aspire trusts and serves the ASP.NET Core development certificate by default. On macOS its
        // private key lives in the login keychain, which refuses a process without a desktop session
        // (SSH, CI agents) instead of prompting. These tests use no HTTPS endpoint, so they opt out.
        _previousCertificateVariables =
        [
            ("ASPIRE_DEVELOPER_CERTIFICATE_DEFAULT_TRUST", Environment.GetEnvironmentVariable("ASPIRE_DEVELOPER_CERTIFICATE_DEFAULT_TRUST")),
            ("ASPIRE_DEVELOPER_CERTIFICATE_DEFAULT_HTTPS_TERMINATION", Environment.GetEnvironmentVariable("ASPIRE_DEVELOPER_CERTIFICATE_DEFAULT_HTTPS_TERMINATION")),
        ];
        foreach (var (name, _) in _previousCertificateVariables)
        {
            Environment.SetEnvironmentVariable(name, "false");
        }
    }

    /// <summary>
    /// The CDK runtime refuses its default package cache when a parent of the home folder belongs to neither the user nor
    /// root, as in a container without root. It accepts a folder that is named for it.
    /// </summary>
    [Before(TestSession)]
    public static void UseOwnJsiiPackageCache() => Environment.SetEnvironmentVariable(
        "JSII_RUNTIME_PACKAGE_CACHE_ROOT", Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "jsii-package-cache")));

    [After(TestSession)]
    public static void RestoreDeveloperCertificates()
    {
        foreach (var (name, value) in _previousCertificateVariables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
