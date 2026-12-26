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

    [After(TestSession)]
    public static void RestoreDeveloperCertificates()
    {
        foreach (var (name, value) in _previousCertificateVariables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
