using Aspire.Hosting.LocalStack.Aws.Annotations;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class AwsUpstreamTypesTests
{
    [Test]
    [Arguments(AwsUpstreamTypes.CloudFormationReferenceAnnotation, "CloudFormationReferenceAnnotation")]
    [Arguments(AwsUpstreamTypes.SdkResourceAnnotation, "SDKResourceAnnotation")]
    [Arguments(AwsUpstreamTypes.SqsEventSourceResource, "SQSEventSourceResource")]
    [Arguments(AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "DynamoDBStreamsEventSourceResource")]
    public async Task Every_Internal_Type_Name_Resolves_In_The_Pinned_Aws_Assembly(string fullName, string expectedTypeName)
    {
        var type = typeof(IAWSResource).Assembly.GetType(fullName, throwOnError: false);

        await Assert.That(type).IsNotNull();
        await Assert.That(type!.FullName).IsEqualTo(fullName);
        await Assert.That(type.Name).IsEqualTo(expectedTypeName);
        await Assert.That(type.IsPublic).IsFalse();
    }

    [Test]
    [Arguments(AwsUpstreamTypes.CloudFormationReferenceAnnotation, "Aspire.Hosting.AWS.CloudFormation.CloudFormationReferenceAnnotation")]
    [Arguments(AwsUpstreamTypes.SqsEventSourceResource, "Aspire.Hosting.AWS.Lambda.SQSEventSourceResource")]
    [Arguments(AwsUpstreamTypes.DynamoDbStreamsEventSourceResource, "Aspire.Hosting.AWS.Lambda.DynamoDBStreamsEventSourceResource")]
    public async Task Pinned_Aws_Internal_Types_Have_The_Expected_Full_Names(string configuredName, string expectedFullName)
    {
        await Assert.That(configuredName).IsEqualTo(expectedFullName);
    }

    [Test]
    public async Task Orchestrator_Type_Name_Matches_A_Real_Aspire_Run_Mode_Hosted_Service()
    {
        // Do not register LocalStack: Aspire itself must supply the service independently of our lookup.
        var builder = AwsBridgeTests.CreateRunBuilder();
        await using var app = builder.Build();
        var matchingTypes = app.Services.GetServices<IHostedService>()
            .Select(service => service.GetType())
            .Where(type => type.Assembly == typeof(DistributedApplication).Assembly &&
                type.FullName == AwsUpstreamTypes.AspireOrchestratorHostService);

        await Assert.That(matchingTypes).HasSingleItem()
            .Because($"Aspire run mode must register {AwsUpstreamTypes.AspireOrchestratorHostService}");
    }

    [Test]
    public async Task SdkResourceAnnotation_Is_An_Annotation_Type()
    {
        var type = typeof(IAWSResource).Assembly.GetType(AwsUpstreamTypes.SdkResourceAnnotation, throwOnError: true);

        await Assert.That(typeof(IResourceAnnotation).IsAssignableFrom(type)).IsTrue();
    }

    [Test]
    public async Task CloudFormationReferenceAnnotation_Is_An_Annotation_Type()
    {
        var type = typeof(IAWSResource).Assembly.GetType(AwsUpstreamTypes.CloudFormationReferenceAnnotation, throwOnError: true);

        await Assert.That(typeof(IResourceAnnotation).IsAssignableFrom(type)).IsTrue();
    }

    [Test]
    [Arguments(AwsUpstreamTypes.SqsEventSourceResource)]
    [Arguments(AwsUpstreamTypes.DynamoDbStreamsEventSourceResource)]
    public async Task Pollers_Derive_From_ExecutableResource(string fullName)
    {
        var type = typeof(IAWSResource).Assembly.GetType(fullName, throwOnError: true);

        await Assert.That(typeof(ExecutableResource).IsAssignableFrom(type)).IsTrue();
    }

    [Test]
    [Arguments("Aspire.Hosting.ApplicationModel.ExecutableResource", true)]
    [Arguments("aspire.Hosting.ApplicationModel.ExecutableResource", false)]
    [Arguments("ExecutableResource", false)]
    [Arguments("Aspire.Hosting.ApplicationModel.ExecutableResourceExtra", false)]
    public async Task Is_Matches_Only_The_Exact_Ordinal_Full_Name(string fullName, bool expected)
    {
        var resource = new ExecutableResource("worker", "not-run", ".");

        await Assert.That(AwsUpstreamTypes.Is(resource, fullName)).IsEqualTo(expected);
    }

    [Test]
    public async Task HasAnnotation_Scans_All_Annotations_For_An_Exact_Ordinal_Full_Name()
    {
        var resource = new ExecutableResource("worker", "not-run", ".");
        var unrelated = new ExecutableResource("other", "not-run", ".");
        var annotationType = typeof(IAWSResource).Assembly.GetType(AwsUpstreamTypes.CloudFormationReferenceAnnotation, throwOnError: true)!;
        var annotation = (IResourceAnnotation)Activator.CreateInstance(
            annotationType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: ["worker"],
            culture: null)!;

        await Assert.That(AwsUpstreamTypes.HasAnnotation(resource, AwsUpstreamTypes.CloudFormationReferenceAnnotation)).IsFalse();
        resource.Annotations.Add(new AwsAutoWiredAnnotation(unrelated));
        await Assert.That(AwsUpstreamTypes.HasAnnotation(resource, AwsUpstreamTypes.CloudFormationReferenceAnnotation)).IsFalse();
        resource.Annotations.Add(annotation);
        await Assert.That(AwsUpstreamTypes.HasAnnotation(resource, AwsUpstreamTypes.CloudFormationReferenceAnnotation)).IsTrue();
        await Assert.That(AwsUpstreamTypes.HasAnnotation(resource, "aspire.Hosting.AWS.CloudFormation.CloudFormationReferenceAnnotation")).IsFalse();
        await Assert.That(AwsUpstreamTypes.HasAnnotation(resource, "CloudFormationReferenceAnnotation")).IsFalse();
    }
}
