namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

/// <summary>Pins the CommunityToolkit Floci Azure type that the Azure composition guard recognizes by name.</summary>
public class CommunityToolkitAzureTypesTests
{
    private const string ToolkitAssembly = "CommunityToolkit.Aspire.Hosting.Floci";
    private const string SharedFlociBase = "Aspire.Hosting.ApplicationModel.FlociContainerResource";

    [Test]
    public async Task Floci_Azure_Type_Name_Resolves_In_The_Pinned_Toolkit_Assembly()
    {
        var type = typeof(FlociAzureContainerResource);

        await Assert.That(type.FullName).IsEqualTo(CommunityToolkitAzureTypes.FlociAzureContainerResource);
        await Assert.That(type.Assembly.GetName().Name).IsEqualTo(ToolkitAssembly);
        await Assert.That(type.IsPublic).IsTrue();
        await Assert.That(type.IsSealed).IsFalse();
    }

    [Test]
    public async Task Floci_Azure_Derives_From_The_Shared_Floci_Container_Base()
    {
        var baseType = typeof(FlociAzureContainerResource).BaseType;

        await Assert.That(baseType?.FullName).IsEqualTo(SharedFlociBase);
        await Assert.That(baseType!.IsAbstract).IsTrue();
        await Assert.That(baseType.BaseType).IsEqualTo(typeof(ContainerResource));
    }

    [Test]
    public async Task Toolkit_Aws_And_Gcp_Share_The_Base_But_Are_Not_Azure()
    {
        foreach (var type in new[] { typeof(FlociAwsContainerResource), typeof(FlociGcpContainerResource) })
        {
            await Assert.That(type.BaseType?.FullName).IsEqualTo(SharedFlociBase);
            await Assert.That(typeof(FlociAzureContainerResource).IsAssignableFrom(type)).IsFalse();
        }
    }

    [Test]
    public async Task IsOrDerivesFrom_Matches_Only_The_Exact_Name_Of_The_Type_Or_An_Ancestor()
    {
        var azure = new FlociAzureContainerResource("azure");
        var aws = new FlociAwsContainerResource("aws");
        var gcp = new FlociGcpContainerResource("gcp");

        await Assert.That(CommunityToolkitAzureTypes.IsOrDerivesFrom(azure, CommunityToolkitAzureTypes.FlociAzureContainerResource)).IsTrue();
        await Assert.That(CommunityToolkitAzureTypes.IsOrDerivesFrom(aws, CommunityToolkitAzureTypes.FlociAzureContainerResource)).IsFalse();
        await Assert.That(CommunityToolkitAzureTypes.IsOrDerivesFrom(gcp, CommunityToolkitAzureTypes.FlociAzureContainerResource)).IsFalse();
        await Assert.That(CommunityToolkitAzureTypes.IsOrDerivesFrom(azure, "aspire.hosting.applicationmodel.FlociAzureContainerResource")).IsFalse();
        await Assert.That(CommunityToolkitAzureTypes.IsOrDerivesFrom(azure, "FlociAzureContainerResource")).IsFalse();
    }
}
