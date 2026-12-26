namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureEndpointTranslatorTests
{
    [Test]
    [Arguments("https://myacct01.blob.core.windows.net/", "https://127.0.0.1:41234/myacct01")]
    [Arguments("https://myacct01.dfs.core.windows.net/", "https://127.0.0.1:41234/myacct01")]
    [Arguments("https://myacct01.queue.core.windows.net/", "https://127.0.0.1:41234/myacct01-queue")]
    [Arguments("https://myacct01.table.core.windows.net/", "https://127.0.0.1:41234/myacct01-table")]
    public async Task Floci_Storage_Endpoints_Become_Loopback_Path_Style_On_The_Dynamic_Port(string advertised, string expected)
    {
        await Assert.That(AzureEndpointTranslator.TranslateForFloci(advertised, "myacct01", 41234)).IsEqualTo(new Uri(expected));
    }

    [Test]
    public async Task LocalStack_Storage_Endpoint_Keeps_Its_Https_Authority_And_Port()
    {
        const string advertised = "https://lsacct01.blob.core.azure.localhost.localstack.cloud:52917/";

        await Assert.That(AzureEndpointTranslator.TranslateForLocalStack(advertised, "lsacct01", 52917)).IsEqualTo(new Uri(advertised));
    }

    [Test]
    [Arguments("https://myacct01.blob.core.windows.net.attacker.example/")]
    [Arguments("https://evil.myacct01.blob.core.windows.net/")]
    [Arguments("https://otheracct.blob.core.windows.net/")]
    [Arguments("https://management.azure.com/")]
    [Arguments("https://myacct01.blob.core.windows.net/unexpected-path")]
    [Arguments("https://user:pass@myacct01.blob.core.windows.net/")]
    [Arguments("https://myacct01.blob.core.windows.net/?sig=leaked")]
    public async Task Floci_Translator_Rejects_Lookalikes_Wrong_Account_And_Invalid_Uris(string invalidAddress)
    {
        await Assert.ThrowsAsync<DistributedApplicationException>(() => Task.FromResult(
            AzureEndpointTranslator.TranslateForFloci(invalidAddress, "myacct01", 41234)));
    }

    [Test]
    [Arguments("http://lsacct01.blob.core.azure.localhost.localstack.cloud:52917/")]
    [Arguments("https://lsacct01.blob.core.azure.localhost.localstack.cloud:4566/")]
    [Arguments("https://lsacct01.blob.core.azure.localhost.localstack.cloud.evil.example:52917/")]
    [Arguments("https://otheracct.blob.core.azure.localhost.localstack.cloud:52917/")]
    [Arguments("https://lsacct01.blob.core.windows.net:52917/")]
    public async Task LocalStack_Translator_Rejects_NonHttps_Stale_Port_And_Lookalikes(string invalidAddress)
    {
        await Assert.ThrowsAsync<DistributedApplicationException>(() => Task.FromResult(
            AzureEndpointTranslator.TranslateForLocalStack(invalidAddress, "lsacct01", 52917)));
    }

    [Test]
    [Arguments("http://127.0.0.1:41234/myacct01/blob")]
    [Arguments("https://login.microsoftonline.com/common")]
    [Arguments("https://127.0.0.1:4566/myacct01/blob")]
    [Arguments("https://user:pass@127.0.0.1:41234/myacct01")]
    [Arguments("https://127.0.0.1:41234/myacct01?sig=1")]
    [Arguments("https://user:pass@127.0.0.1:41234/myacct01?sig=1")]
    [Arguments("https://127.0.0.1:41234/myacct01#fragment")]
    public async Task Redirect_Validator_Rejects_Scheme_Downgrade_Cross_Authority_And_UserInfo_Or_Query_Redirects(string target)
    {
        var current = new Uri("https://127.0.0.1:41234/myacct01");

        await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            AzureEndpointTranslator.ValidateRedirectTarget(current, new Uri(target), "Floci Azure");
            return Task.CompletedTask;
        });
    }

    [Test]
    public async Task Redirect_Validator_Allows_Same_Authority_Https_Redirect()
    {
        var current = new Uri("https://127.0.0.1:41234/myacct01");

        await Assert.That(() =>
            AzureEndpointTranslator.ValidateRedirectTarget(current, new Uri("https://127.0.0.1:41234/myacct01/container"), "Floci Azure"))
            .ThrowsNothing();
    }
}
