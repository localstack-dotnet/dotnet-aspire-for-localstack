using Aspire.Hosting.LocalStack.Aws.Annotations;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public class AwsUpstreamTypesTests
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

    [Test]
    [Arguments(AwsUpstreamTypes.CloudFormationReferenceAnnotation)]
    [Arguments(AwsUpstreamTypes.ConstructReferenceAnnotation)]
    public async Task Reference_Annotations_Expose_A_NonPublic_String_TargetResource(string fullName)
    {
        var type = typeof(IAWSResource).Assembly.GetType(fullName, throwOnError: true)!;
        var property = type.GetProperty("TargetResource", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        object[] constructorArgs = fullName == AwsUpstreamTypes.ConstructReferenceAnnotation
            ? ["consumer", "QueueUrl"]
            : ["consumer"];
        var annotation = Activator.CreateInstance(
            type,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: constructorArgs,
            culture: null)!;

        await Assert.That(typeof(IResourceAnnotation).IsAssignableFrom(type)).IsTrue();
        await Assert.That(property).IsNotNull();
        await Assert.That(property!.PropertyType).IsEqualTo(typeof(string));
        await Assert.That(property.GetMethod?.IsPublic).IsFalse();
        await Assert.That(property.GetValue(annotation)).IsEqualTo("consumer");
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

        var construct = Substitute.For<Aspire.Hosting.AWS.CDK.IConstructResource>();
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
    [Arguments(AwsUpstreamTypes.CloudFormationReferenceAnnotation, "missing")]
    [Arguments(AwsUpstreamTypes.CloudFormationReferenceAnnotation, "wrong-type")]
    [Arguments(AwsUpstreamTypes.CloudFormationReferenceAnnotation, "null-value")]
    [Arguments(AwsUpstreamTypes.ConstructReferenceAnnotation, "missing")]
    public async Task ReferencesAwsResource_Fails_Closed_When_TargetResource_Shape_Changes(string fullName, string defect)
    {
        var annotation = CreateDynamicAnnotation(fullName, defect);
        IResource resource;
        if (fullName == AwsUpstreamTypes.CloudFormationReferenceAnnotation)
        {
            var stack = Substitute.For<ICloudFormationTemplateResource>();
            ResourceAnnotationCollection annotations = [annotation];
            stack.Name.Returns("broken-stack");
            stack.Annotations.Returns(annotations);
            resource = stack;
        }
        else
        {
            var construct = Substitute.For<Aspire.Hosting.AWS.CDK.IConstructResource>();
            ResourceAnnotationCollection annotations = [annotation];
            construct.Name.Returns("broken-stack");
            construct.Annotations.Returns(annotations);
            resource = construct;
        }

        var expectedVersion = typeof(IAWSResource).Assembly.GetName().Version!.ToString();
        var error = await Assert.That(() => AwsUpstreamTypes.ReferencesAwsResource(new ContainerResource("consumer", "img"), [resource]))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(error!.Message).Contains("'broken-stack'").And.Contains(fullName).And.Contains(expectedVersion);
    }

    private static IResourceAnnotation CreateDynamicAnnotation(string fullName, string defect)
    {
        var assemblyName = new AssemblyName("DynamicAwsAnnotationProbe_" + Guid.NewGuid().ToString("N"));
        var module = System.Reflection.Emit.AssemblyBuilder
            .DefineDynamicAssembly(assemblyName, System.Reflection.Emit.AssemblyBuilderAccess.Run)
            .DefineDynamicModule("Main");
        var typeBuilder = module.DefineType(fullName, TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class);
        typeBuilder.AddInterfaceImplementation(typeof(IResourceAnnotation));
        if (defect == "wrong-type")
        {
            var field = typeBuilder.DefineField("_target", typeof(int), FieldAttributes.Private);
            var property = typeBuilder.DefineProperty("TargetResource", PropertyAttributes.None, typeof(int), null);
            var getter = typeBuilder.DefineMethod("get_TargetResource", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                typeof(int), Type.EmptyTypes);
            var il = getter.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Ldfld, field);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            property.SetGetMethod(getter);
        }
        else if (defect == "null-value")
        {
            var property = typeBuilder.DefineProperty("TargetResource", PropertyAttributes.None, typeof(string), null);
            var getter = typeBuilder.DefineMethod("get_TargetResource", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                typeof(string), Type.EmptyTypes);
            var il = getter.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldnull);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            property.SetGetMethod(getter);
        }

        return (IResourceAnnotation)Activator.CreateInstance(typeBuilder.CreateType())!;
    }
}
