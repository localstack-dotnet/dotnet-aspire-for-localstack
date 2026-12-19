namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>Pins the CommunityToolkit Floci type that the composition guard recognizes by name.</summary>
public class CommunityToolkitTypesTests
{
    private const string ToolkitAssembly = "CommunityToolkit.Aspire.Hosting.Floci";
    private const string SharedFlociBase = "Aspire.Hosting.ApplicationModel.FlociContainerResource";

    [Test]
    public async Task Floci_Aws_Type_Name_Resolves_In_The_Pinned_Toolkit_Assembly()
    {
        var type = typeof(FlociAwsContainerResource);

        await Assert.That(type.FullName).IsEqualTo(CommunityToolkitTypes.FlociAwsContainerResource);
        await Assert.That(type.Assembly.GetName().Name).IsEqualTo(ToolkitAssembly);
        await Assert.That(type.IsPublic).IsTrue();
        await Assert.That(type.IsSealed).IsFalse();
    }

    [Test]
    public async Task Floci_Aws_Derives_From_The_Shared_Floci_Container_Base()
    {
        var baseType = typeof(FlociAwsContainerResource).BaseType;

        await Assert.That(baseType?.FullName).IsEqualTo(SharedFlociBase);
        await Assert.That(baseType!.IsAbstract).IsTrue();
        await Assert.That(baseType.BaseType).IsEqualTo(typeof(ContainerResource));
    }

    [Test]
    public async Task Toolkit_Azure_And_Gcp_Share_The_Base_But_Are_Not_Aws()
    {
        foreach (var type in new[] { typeof(FlociAzureContainerResource), typeof(FlociGcpContainerResource) })
        {
            await Assert.That(type.BaseType?.FullName).IsEqualTo(SharedFlociBase);
            await Assert.That(typeof(FlociAwsContainerResource).IsAssignableFrom(type)).IsFalse();
        }
    }

    [Test]
    public async Task IsOrDerivesFrom_Matches_Only_The_Exact_Name_Of_The_Type_Or_An_Ancestor()
    {
        var aws = new FlociAwsContainerResource("aws");
        var azure = new FlociAzureContainerResource("azure");

        await Assert.That(CommunityToolkitTypes.IsOrDerivesFrom(aws, CommunityToolkitTypes.FlociAwsContainerResource)).IsTrue();
        await Assert.That(CommunityToolkitTypes.IsOrDerivesFrom(azure, CommunityToolkitTypes.FlociAwsContainerResource)).IsFalse();
        await Assert.That(CommunityToolkitTypes.IsOrDerivesFrom(aws, "aspire.hosting.applicationmodel.FlociAwsContainerResource")).IsFalse();
        await Assert.That(CommunityToolkitTypes.IsOrDerivesFrom(aws, "FlociAwsContainerResource")).IsFalse();
    }
}
