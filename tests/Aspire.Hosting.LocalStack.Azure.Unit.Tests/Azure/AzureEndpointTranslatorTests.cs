namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public class AzureEndpointTranslatorTests
{
    [Test]
    public async Task Floci_Host_View_Translates_Storage_Endpoints_To_Loopback_Path_Style_On_Dynamic_Port()
    {
        var blob = AzureEndpointTranslator.TranslateForFloci(
            "https://myacct01.blob.core.windows.net/",
            expectedAccountName: "myacct01",
            emulatorResourceName: "floci-az",
            allocatedHostPort: 41234,
            containerPort: 10000,
            AzureEndpointView.Host);
        var queue = AzureEndpointTranslator.TranslateForFloci(
            "https://myacct01.queue.core.windows.net/",
            expectedAccountName: "myacct01",
            emulatorResourceName: "floci-az",
            allocatedHostPort: 41234,
            containerPort: 10000,
            AzureEndpointView.Host);
        var table = AzureEndpointTranslator.TranslateForFloci(
            "https://myacct01.table.core.windows.net/",
            expectedAccountName: "myacct01",
            emulatorResourceName: "floci-az",
            allocatedHostPort: 41234,
            containerPort: 10000,
            AzureEndpointView.Host);

        await Assert.That(blob.LogicalUri).IsEqualTo(new Uri("https://127.0.0.1:41234/myacct01"));
        await Assert.That(blob.ExpectedHostHeader).IsEqualTo("127.0.0.1:41234");
        await Assert.That(blob.TlsServerName).IsEqualTo("127.0.0.1");
        await Assert.That(blob.ActualPeerHost).IsEqualTo("127.0.0.1");
        await Assert.That(blob.ActualPeerPort).IsEqualTo(41234);
        await Assert.That(blob.AccountName).IsEqualTo("myacct01");
        await Assert.That(blob.ServiceKind).IsEqualTo("blob");
        await Assert.That(blob.RequiresCustomCaTrust).IsTrue();
        await Assert.That(blob.IsLocallyConfinedWithoutPublicDns).IsTrue();

        await Assert.That(queue.LogicalUri).IsEqualTo(new Uri("https://127.0.0.1:41234/myacct01-queue"));
        await Assert.That(table.LogicalUri).IsEqualTo(new Uri("https://127.0.0.1:41234/myacct01-table"));
    }

    [Test]
    public async Task Floci_Container_View_Translates_To_Container_Service_Name_On_PathStyle_Port()
    {
        var blob = AzureEndpointTranslator.TranslateForFloci(
            "https://myacct01.blob.core.windows.net/",
            expectedAccountName: "myacct01",
            emulatorResourceName: "floci-az",
            allocatedHostPort: 41234,
            containerPort: 10000,
            AzureEndpointView.Container);

        await Assert.That(blob.LogicalUri).IsEqualTo(new Uri("https://floci-az:10000/myacct01"));
        await Assert.That(blob.ExpectedHostHeader).IsEqualTo("floci-az:10000");
        await Assert.That(blob.TlsServerName).IsEqualTo("floci-az");
        await Assert.That(blob.ActualPeerHost).IsEqualTo("floci-az");
        await Assert.That(blob.ActualPeerPort).IsEqualTo(10000);
        await Assert.That(blob.RequiresCustomCaTrust).IsTrue();
        await Assert.That(blob.IsLocallyConfinedWithoutPublicDns).IsTrue();
    }

    [Test]
    public async Task LocalStack_Preserves_Https_Authority_With_Dynamic_Port_And_Distinguishes_Dns_Confinement()
    {
        var hostView = AzureEndpointTranslator.TranslateForLocalStack(
            "https://lsacct01.blob.core.azure.localhost.localstack.cloud:52917/",
            expectedAccountName: "lsacct01",
            emulatorResourceName: "ls-az",
            expectedPort: 52917,
            AzureEndpointView.Host);
        var containerWithAlias = AzureEndpointTranslator.TranslateForLocalStack(
            "https://lsacct01.blob.core.azure.localhost.localstack.cloud:52917/",
            expectedAccountName: "lsacct01",
            emulatorResourceName: "ls-az",
            expectedPort: 52917,
            AzureEndpointView.Container,
            containerAliasRegistered: true);

        await Assert.That(hostView.LogicalUri).IsEqualTo(new Uri("https://lsacct01.blob.core.azure.localhost.localstack.cloud:52917/"));
        await Assert.That(hostView.ExpectedHostHeader).IsEqualTo("lsacct01.blob.core.azure.localhost.localstack.cloud:52917");
        await Assert.That(hostView.TlsServerName).IsEqualTo("lsacct01.blob.core.azure.localhost.localstack.cloud");
        await Assert.That(hostView.ActualPeerHost).IsEqualTo("127.0.0.1");
        await Assert.That(hostView.ActualPeerPort).IsEqualTo(52917);
        await Assert.That(hostView.RequiresCustomCaTrust).IsFalse();
        await Assert.That(hostView.IsLocallyConfinedWithoutPublicDns).IsFalse();

        await Assert.That(containerWithAlias.ActualPeerHost).IsEqualTo("ls-az");
        await Assert.That(containerWithAlias.IsLocallyConfinedWithoutPublicDns).IsTrue();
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
            AzureEndpointTranslator.TranslateForFloci(
                invalidAddress,
                expectedAccountName: "myacct01",
                emulatorResourceName: "floci-az",
                allocatedHostPort: 41234,
                containerPort: 10000,
                AzureEndpointView.Host)));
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
            AzureEndpointTranslator.TranslateForLocalStack(
                invalidAddress,
                expectedAccountName: "lsacct01",
                emulatorResourceName: "ls-az",
                expectedPort: 52917,
                AzureEndpointView.Host)));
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
