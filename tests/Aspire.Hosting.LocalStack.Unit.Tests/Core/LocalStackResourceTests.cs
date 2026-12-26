namespace Aspire.Hosting.LocalStack.Unit.Tests.Core;

public sealed class LocalStackResourceTests
{
    [Test]
    public async Task LocalStackResource_Should_Store_Name_And_Identity()
    {
        const string resourceName = "my-localstack";
        var state = TestDataBuilders.CreateHostingOptions();

        var resource = new LocalStackResource(resourceName, state);

        await Assert.That(resource.Name).IsEqualTo(resourceName);
        await Assert.That(resource.Identity).IsEqualTo(TestDataBuilders.CreateIdentity());
    }

    [Test]
    public async Task LocalStackResource_Should_Have_Primary_Endpoint()
    {
        var state = TestDataBuilders.CreateHostingOptions();

        var resource = new LocalStackResource("test-localstack", state);

        await Assert.That(resource.PrimaryEndpoint).IsNotNull();
        await Assert.That(resource.PrimaryEndpoint.EndpointName).IsEqualTo("http");
    }

    [Test]
    public async Task LocalStackResource_Should_Return_Same_Primary_Endpoint_Instance()
    {
        var state = TestDataBuilders.CreateHostingOptions();
        var resource = new LocalStackResource("test-localstack", state);

        var endpoint1 = resource.PrimaryEndpoint;
        var endpoint2 = resource.PrimaryEndpoint;

        await Assert.That(endpoint1).IsSameReferenceAs(endpoint2);
    }

    [Test]
    public async Task LocalStackResource_Should_Have_Correct_Primary_Endpoint_Name()
    {
        var state = TestDataBuilders.CreateHostingOptions();

        var resource = new LocalStackResource("test-localstack", state);

        await Assert.That(resource.PrimaryEndpoint.EndpointName).IsEqualTo(LocalStackResource.PrimaryEndpointName);
        await Assert.That(resource.PrimaryEndpoint.EndpointName).IsEqualTo("http");
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    public async Task LocalStackResource_Should_Throw_ArgumentException_For_Invalid_Name(string invalidName)
    {
        var state = TestDataBuilders.CreateHostingOptions();

        await Assert.That(() => new LocalStackResource(invalidName, state)).ThrowsExactly<ArgumentException>();
    }

    [Test]
    public async Task LocalStackResource_Should_Throw_ArgumentNullException_For_Null_Name()
    {
        var state = TestDataBuilders.CreateHostingOptions();

        await Assert.That(() => new LocalStackResource(null!, state)).ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task LocalStackResource_Should_Be_Container_Resource()
    {
        var state = TestDataBuilders.CreateHostingOptions();

        var resource = new LocalStackResource("test-localstack", state);

        await Assert.That(resource).IsAssignableTo<ContainerResource>();
    }
}
