using Amazon.CDK.AWS.SQS;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Microsoft.Extensions.Hosting;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class AwsUpstreamTypesTests
{
    [Test]
    [Arguments(AwsUpstreamTypes.CloudFormationReferenceAnnotation, "CloudFormationReferenceAnnotation")]
    [Arguments(AwsUpstreamTypes.ConstructReferenceAnnotation, "ConstructReferenceAnnotation")]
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
    [Arguments(AwsUpstreamTypes.ConstructReferenceAnnotation, "Aspire.Hosting.AWS.CDK.ConstructReferenceAnnotation")]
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
                type.FullName == PreOrchestratorHostedService.AspireOrchestratorHostService);

        await Assert.That(matchingTypes).HasSingleItem()
            .Because($"Aspire run mode must register {PreOrchestratorHostedService.AspireOrchestratorHostService}");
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
    }

    [Test]
    [Arguments("aspire.Hosting.AWS.CloudFormation.CloudFormationReferenceAnnotation")]
    [Arguments("CloudFormationReferenceAnnotation")]
    [Arguments("Aspire.Hosting.AWS.CloudFormation.RenamedAnnotation")]
    public async Task An_Object_Of_The_Aws_Integration_Stops_The_Start_When_The_Type_We_Look_For_Is_Gone(string missing)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var stack = builder.AddAWSCloudFormationStack("stack", "existing-stack");
        var consumer = builder.AddContainer("consumer", "unused-test-image").WithReference(stack);
        var version = typeof(IAWSResource).Assembly.GetName().Version;
        Func<bool>[] questions =
        [
            () => AwsUpstreamTypes.Is(stack.Resource, missing),
            () => AwsUpstreamTypes.HasAnnotation(stack.Resource, missing),
            () => AwsUpstreamTypes.HasTargetAnnotation(stack.Resource, missing, consumer.Resource.Name, typeof(IAWSResource).Assembly, _ => null),
        ];

        foreach (var question in questions)
        {
            var error = await Assert.That(() => question()).ThrowsExactly<InvalidOperationException>();
            await Assert.That(error?.Message).StartsWith($"Aspire.Hosting.AWS {version} has no type '{missing}', so it is unknown whether 'Aspire.Hosting.AWS.CloudFormation.");
        }

        await Assert.That(AwsUpstreamTypes.HasAnnotation(new ExecutableResource("worker", "not-run", "."), missing)).IsFalse();
    }

    [Test]
    [NotInParallel(TestLocks.Jsii)]
    public async Task ReferencesAwsResource_Reads_The_Consumer_From_Real_Aws_Annotations()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var stack = builder.AddAWSCloudFormationStack("imported-stack", "existing-stack");
        var wholeStack = builder.AddContainer("whole-stack", "unused-test-image").WithReference(stack);
        var output = builder.AddContainer("output-consumer", "unused-test-image")
            .WithEnvironment("QUEUE_URL", stack.GetOutput("QueueUrl"));
        var cdk = builder.AddAWSCDKStack("cdk-stack");
        var construct = cdk.AddConstruct("queue-construct", scope => new Queue(scope, "Queue"));
        var constructConsumer = builder.AddContainer("construct-consumer", "unused-test-image")
            .WithReference(construct, queue => queue.QueueUrl, "ConstructQueueUrl");

        (ContainerResource Consumer, IResource Referenced)[] references =
        [
            (wholeStack.Resource, stack.Resource),
            (output.Resource, stack.Resource),
            (constructConsumer.Resource, construct.Resource),
        ];
        var recognized = references
            .Where(pair => AwsUpstreamTypes.ReferencesAwsResource(pair.Consumer, [pair.Referenced]))
            .Select(pair => pair.Consumer.Name);

        await Assert.That(recognized).IsEquivalentTo(["whole-stack", "output-consumer", "construct-consumer"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReferencesAwsResource_Matches_Only_The_Exact_Ordinal_Target_Name()
    {
        var stack = Substitute.For<ICloudFormationTemplateResource>();
        ResourceAnnotationCollection stackAnnotations = [];
        stack.Name.Returns("stack");
        stack.Annotations.Returns(stackAnnotations);
        var cfAnnotationType = typeof(IAWSResource).Assembly.GetType(AwsUpstreamTypes.CloudFormationReferenceAnnotation, throwOnError: true)!;
        stackAnnotations.Add((IResourceAnnotation)Activator.CreateInstance(
            cfAnnotationType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: ["consumer"],
            culture: null)!);

        var construct = Substitute.For<IConstructResource>();
        ResourceAnnotationCollection constructAnnotations = [];
        construct.Name.Returns("construct");
        construct.Annotations.Returns(constructAnnotations);
        var constructAnnotationType = typeof(IAWSResource).Assembly.GetType(AwsUpstreamTypes.ConstructReferenceAnnotation, throwOnError: true)!;
        constructAnnotations.Add((IResourceAnnotation)Activator.CreateInstance(
            constructAnnotationType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: ["cdk-consumer", "QueueUrl"],
            culture: null)!);

        IResource[] model = [stack, construct];

        await Assert.That(AwsUpstreamTypes.ReferencesAwsResource(new ContainerResource("consumer", "img"), model)).IsTrue();
        await Assert.That(AwsUpstreamTypes.ReferencesAwsResource(new ContainerResource("cdk-consumer", "img"), model)).IsTrue();
        await Assert.That(AwsUpstreamTypes.ReferencesAwsResource(new ContainerResource("Consumer", "img"), model)).IsFalse();
        await Assert.That(AwsUpstreamTypes.ReferencesAwsResource(new ContainerResource("consumer2", "img"), model)).IsFalse();
        await Assert.That(AwsUpstreamTypes.ReferencesAwsResource(new ContainerResource("cdk", "img"), model)).IsFalse();
        await Assert.That(AwsUpstreamTypes.ReferencesAwsResource(new ContainerResource("waiter", "img"), model)).IsFalse();
    }

    [Test]
    public async Task HasTargetAnnotation_Rejects_A_Matching_Name_From_An_Unexpected_Assembly()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var stack = builder.AddAWSCloudFormationStack("broken-stack", "existing-stack");
        var consumer = builder.AddContainer("consumer", "unused-test-image").WithReference(stack);

        var error = await Assert.That(() => AwsUpstreamTypes.HasTargetAnnotation(stack.Resource,
                AwsUpstreamTypes.CloudFormationReferenceAnnotation, consumer.Resource.Name,
                typeof(AwsUpstreamTypesTests).Assembly, _ => "consumer"))
            .ThrowsExactly<InvalidOperationException>();
        await AssertFailureMessageAsync(error);
    }

    [Test]
    [Arguments("missing method")]
    [Arguments("type load")]
    [Arguments("null")]
    public async Task HasTargetAnnotation_Fails_Closed_When_The_Accessor_Fails(string defect)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var stack = builder.AddAWSCloudFormationStack("broken-stack", "existing-stack");
        var consumer = builder.AddContainer("consumer", "unused-test-image").WithReference(stack);
        Exception? cause = defect switch
        {
            "missing method" => new MissingMethodException("TargetResource getter"),
            "type load" => new TypeLoadException("CloudFormation reference annotation"),
            _ => null,
        };

        var error = await Assert.That(() => AwsUpstreamTypes.HasTargetAnnotation(stack.Resource,
                AwsUpstreamTypes.CloudFormationReferenceAnnotation, consumer.Resource.Name,
                typeof(IAWSResource).Assembly, _ => cause is null ? null : throw cause))
            .ThrowsExactly<InvalidOperationException>();
        await AssertFailureMessageAsync(error);
        await Assert.That(error?.InnerException).IsEqualTo(cause);
    }

    [Test]
    [Arguments(typeof(DllNotFoundException))]
    [Arguments(typeof(EntryPointNotFoundException))]
    public async Task HasTargetAnnotation_Propagates_Native_Load_Failures_Unchanged(Type failureType)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var stack = builder.AddAWSCloudFormationStack("broken-stack", "existing-stack");
        var consumer = builder.AddContainer("consumer", "unused-test-image").WithReference(stack);
        var failure = (Exception)Activator.CreateInstance(failureType, "native-load-canary")!;

        var error = await Assert.That(() => AwsUpstreamTypes.HasTargetAnnotation(stack.Resource,
                AwsUpstreamTypes.CloudFormationReferenceAnnotation, consumer.Resource.Name,
                typeof(IAWSResource).Assembly, _ => throw failure))
            .Throws<Exception>();
        await Assert.That(error).IsSameReferenceAs(failure);
    }

    private static async Task AssertFailureMessageAsync(InvalidOperationException? error)
    {
        var version = typeof(IAWSResource).Assembly.GetName().Version;
        await Assert.That(error?.Message).IsEqualTo(
            $"Resource 'broken-stack' carries 'Aspire.Hosting.AWS.CloudFormation.CloudFormationReferenceAnnotation', but Aspire.Hosting.AWS {version} does not expose a readable string 'TargetResource' property on it.");
    }
}
