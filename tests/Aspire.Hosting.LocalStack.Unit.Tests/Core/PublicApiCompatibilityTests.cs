namespace Aspire.Hosting.LocalStack.Unit.Tests.Core;

public class PublicApiCompatibilityTests
{
    private static readonly Type BuilderType = typeof(IDistributedApplicationBuilder);
    private static readonly Type StringType = typeof(string);
    private static readonly Type LegacyOptionsType = typeof(ILocalStackOptions);
    private static readonly Type AwsConfigType = typeof(IAWSSDKConfig);
    private static readonly Type HostingCallbackType = typeof(Action<LocalStackHostingOptions>);

    [Test]
    public async Task AddLocalStack_Should_Remove_Released_AllOptional_ClientOptions_Overload()
    {
        var methods = PublicAddLocalStackMethods().Where(method => method.GetParameters()
            .Any(parameter => parameter.ParameterType == LegacyOptionsType || parameter.ParameterType == AwsConfigType));
        await Assert.That(methods).IsEmpty();
    }

    [Test]
    public async Task AddLocalStack_Has_One_Entry_With_A_Name_And_One_Options_Callback()
    {
        var methods = PublicAddLocalStackMethods().ToArray();
        await Assert.That(methods).HasSingleItem();
        var method = methods.Single();
        var nullability = new NullabilityInfoContext();
        await Assert.That(method.ReturnType).IsEqualTo(typeof(IResourceBuilder<LocalStackResource>));
        await Assert.That(nullability.Create(method.ReturnParameter).ReadState).IsEqualTo(NullabilityState.NotNull);
        var parameters = method.GetParameters();
        await Assert.That(parameters.Length).IsEqualTo(3);
        await Assert.That(parameters[0].ParameterType).IsEqualTo(BuilderType);
        await Assert.That(parameters[1].ParameterType).IsEqualTo(StringType);
        await Assert.That(parameters[2].ParameterType).IsEqualTo(HostingCallbackType);
        await Assert.That(parameters[1].Name).IsEqualTo("name");
        await Assert.That(parameters[1].IsOptional).IsTrue();
        await Assert.That(parameters[1].DefaultValue as string).IsEqualTo("localstack");
        await Assert.That(parameters[1].GetCustomAttribute<ResourceNameAttribute>()).IsNotNull();
        await Assert.That(parameters[2].Name).IsEqualTo("configure");
        await Assert.That(parameters[2].IsOptional).IsTrue();
        await Assert.That(parameters[2].DefaultValue).IsNull();
        await Assert.That(nullability.Create(parameters[2]).ReadState).IsEqualTo(NullabilityState.Nullable);
    }

    [Test]
    public async Task AddLocalStack_Should_Not_Use_OverloadResolutionPriorityAttribute()
    {
        var overloadPriorityAttributes = PublicAddLocalStackMethods()
            .SelectMany(method => method.GetCustomAttributesData())
            .Where(attribute => string.Equals(
                attribute.AttributeType.FullName,
                "System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute",
                StringComparison.Ordinal))
            .ToArray();

        await Assert.That(overloadPriorityAttributes).IsEmpty();
    }

    [Test]
    public async Task ClientShaped_Resource_And_Configuration_Apis_Should_Be_Removed()
    {
        var constructor = typeof(LocalStackResource).GetConstructor(
            BindingFlags.Public | BindingFlags.Instance, binder: null,
            [typeof(string), typeof(ILocalStackOptions)], modifiers: null);
        var factory = typeof(LocalStackResourceBuilderExtensions).GetMethod(
            "AddLocalStackOptions", BindingFlags.Public | BindingFlags.Static);

        await Assert.That(constructor).IsNull();
        await Assert.That(typeof(LocalStackResource).GetProperty("Options")).IsNull();
        await Assert.That(factory).IsNull();
        await Assert.That(typeof(LocalStackResource).Assembly.GetType(
            "Aspire.Hosting.LocalStack.Configuration.LocalStackConfigurationExtensions")).IsNull();
    }

    [Test]
    public async Task Vendor_Fluent_Methods_Extend_The_LocalStack_Builder()
    {
        var localStackBuilder = typeof(IResourceBuilder<LocalStackResource>);
        await AssertVendorExtension("WithAuthToken", localStackBuilder, typeof(IResourceBuilder<ParameterResource>));
        await AssertVendorExtension("WithLegacyRuntime", localStackBuilder);
        await AssertVendorExtension("WithEagerServices", localStackBuilder, typeof(AwsEmulatorService[]));
        await AssertVendorExtension("WithDockerSocket", localStackBuilder);
        await AssertVendorExtension("WithLogLevel", localStackBuilder, typeof(Microsoft.Extensions.Logging.LogLevel));
        var assembly = typeof(LocalStackResource).Assembly;
        await Assert.That(assembly.GetType("Aspire.Hosting.LocalStack.LocalStackServices")).IsNull();
        await Assert.That(typeof(AwsEmulatorService).IsEnum).IsTrue();
        await Assert.That(typeof(AwsEmulatorService).IsPublic).IsTrue();
        await Assert.That(typeof(AwsEmulatorService).Namespace).IsEqualTo("Aspire.Hosting.LocalStack");
        await Assert.That(assembly.GetType("Aspire.Hosting.LocalStack.Container.LocalStackLogLevel")).IsNull();
        await Assert.That(assembly.GetType("Aspire.Hosting.LocalStack.LocalStackContainerOptions")).IsNull();
        await Assert.That(assembly.GetType("Aspire.Hosting.LocalStackContainerOptionsExtensions")).IsNull();
    }

    [Test]
    public async Task Emulator_Is_An_Endpoint_Resource_Not_A_Connection_String()
    {
        var assembly = typeof(LocalStackResource).Assembly;
        var removedMembers = assembly.GetExportedTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.Name is "UseLocalStack" or "AddAWSCDKBootstrapCloudFormationTemplateForLocalStack")
            .ToArray();

        await Assert.That(typeof(LocalStackResource).IsAssignableTo(typeof(IResourceWithConnectionString))).IsFalse();
        await Assert.That(typeof(LocalStackResource).IsAssignableTo(typeof(IResourceWithEndpoints))).IsTrue();
        await Assert.That(typeof(LocalStackResource).IsAssignableTo(typeof(IResourceWithCustomWithReference<LocalStackResource>))).IsTrue();
        await Assert.That(typeof(LocalStackResource).GetProperty("ConnectionStringExpression")).IsNull();
        await Assert.That(assembly.GetType("Aspire.Hosting.ApplicationModel.ILocalStackResource")).IsNull();
        await Assert.That(assembly.GetType("Aspire.Hosting.LocalStackCloudFormationResourceExtensions")).IsNull();
        await Assert.That(assembly.GetType("Aspire.Hosting.LocalStackProjectExtensions")).IsNull();
        await Assert.That(removedMembers).IsEmpty();
    }

    [Test]
    public async Task Emulator_Reference_Is_The_Only_Public_Workload_Reference()
    {
        var references = typeof(LocalStackResourceBuilderExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name == "WithReference" && method.IsGenericMethodDefinition).ToArray();

        await Assert.That(references).HasSingleItem();
        var parameters = references[0].GetParameters();
        await Assert.That(parameters.Length).IsEqualTo(2);
        await Assert.That(parameters[1].ParameterType).IsEqualTo(typeof(IResourceBuilder<LocalStackResource>));
        await Assert.That(parameters[1].IsOptional).IsFalse();
    }

    [Test]
    public async Task AddFlociForAws_Has_One_Entry_With_A_Name_And_One_Options_Callback()
    {
        var methods = PublicAddFlociForAwsMethods().ToArray();
        await Assert.That(methods).HasSingleItem();
        var method = methods.Single();
        var nullability = new NullabilityInfoContext();
        await Assert.That(method.ReturnType).IsEqualTo(typeof(IResourceBuilder<FlociAwsResource>));
        await Assert.That(nullability.Create(method.ReturnParameter).ReadState).IsEqualTo(NullabilityState.NotNull);
        var parameters = method.GetParameters();
        await Assert.That(parameters.Length).IsEqualTo(3);
        await Assert.That(parameters[0].ParameterType).IsEqualTo(BuilderType);
        await Assert.That(parameters[1].ParameterType).IsEqualTo(StringType);
        await Assert.That(parameters[2].ParameterType).IsEqualTo(typeof(Action<FlociAwsHostingOptions>));
        await Assert.That(parameters[1].Name).IsEqualTo("name");
        await Assert.That(parameters[1].IsOptional).IsTrue();
        await Assert.That(parameters[1].DefaultValue as string).IsEqualTo("floci");
        await Assert.That(parameters[1].GetCustomAttribute<ResourceNameAttribute>()).IsNotNull();
        await Assert.That(parameters[2].Name).IsEqualTo("configure");
        await Assert.That(parameters[2].IsOptional).IsTrue();
        await Assert.That(parameters[2].DefaultValue).IsNull();
        await Assert.That(nullability.Create(parameters[2]).ReadState).IsEqualTo(NullabilityState.Nullable);
    }

    [Test]
    public async Task AddFlociForAws_Should_Not_Use_OverloadResolutionPriorityAttribute()
    {
        var overloadPriorityAttributes = PublicAddFlociForAwsMethods()
            .SelectMany(method => method.GetCustomAttributesData())
            .Where(attribute => string.Equals(
                attribute.AttributeType.FullName,
                "System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute",
                StringComparison.Ordinal))
            .ToArray();

        await Assert.That(overloadPriorityAttributes).IsEmpty();
    }

    [Test]
    public async Task FlociAwsResource_Is_An_Endpoint_Resource_Not_A_Connection_String()
    {
        await Assert.That(typeof(FlociAwsResource).IsAssignableTo(typeof(IResourceWithConnectionString))).IsFalse();
        await Assert.That(typeof(FlociAwsResource).IsAssignableTo(typeof(IResourceWithEndpoints))).IsTrue();
        await Assert.That(typeof(FlociAwsResource).GetProperty("ConnectionStringExpression")).IsNull();
        await Assert.That(typeof(FlociAwsResource).IsSealed).IsTrue();
        await Assert.That(typeof(FlociAwsResource).Namespace).IsEqualTo("Aspire.Hosting.ApplicationModel");
        await Assert.That(typeof(FlociAwsHostingOptions).Namespace).IsEqualTo("Aspire.Hosting.LocalStack");
    }

    [Test]
    public async Task Floci_Reference_Is_The_Only_Public_Workload_Reference()
    {
        var references = typeof(FlociAwsResourceBuilderExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name == "WithReference" && method.IsGenericMethodDefinition).ToArray();

        await Assert.That(references).HasSingleItem();
        var parameters = references[0].GetParameters();
        await Assert.That(parameters.Length).IsEqualTo(2);
        await Assert.That(parameters[1].ParameterType).IsEqualTo(typeof(IResourceBuilder<FlociAwsResource>));
        await Assert.That(parameters[1].IsOptional).IsFalse();
    }

    [Test]
    public async Task Vendor_Fluent_Methods_Extend_The_Floci_Builder()
    {
        var flociBuilder = typeof(IResourceBuilder<FlociAwsResource>);
        await AssertFlociExtension("WithDockerSocket", flociBuilder);
        await AssertFlociExtension("WithLogLevel", flociBuilder, typeof(Microsoft.Extensions.Logging.LogLevel));
        await AssertFlociExtension("WithDataVolume", flociBuilder, typeof(string));
        await AssertFlociExtension("WithEagerServices", flociBuilder, typeof(AwsEmulatorService[]));
    }

    private static async Task AssertFlociExtension(string name, Type builder, params Type[] parameters)
    {
        var methods = typeof(FlociAwsResourceBuilderExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => string.Equals(method.Name, name, StringComparison.Ordinal)).ToArray();
        await Assert.That(methods).HasSingleItem();
        var method = methods.Single();
        await Assert.That(method.GetParameters().Select(parameter => parameter.ParameterType))
            .IsEquivalentTo([builder, .. parameters], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(method.ReturnType).IsEqualTo(builder);
        await Assert.That(method.GetCustomAttribute<ExtensionAttribute>()).IsNotNull();
        await Assert.That(method.GetCustomAttribute<ObsoleteAttribute>()).IsNull();
    }

    private static IEnumerable<MethodInfo> PublicAddFlociForAwsMethods()
        => typeof(FlociAwsResourceBuilderExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => string.Equals(method.Name, nameof(FlociAwsResourceBuilderExtensions.AddFlociForAws), StringComparison.Ordinal));

    private static async Task AssertVendorExtension(string name, Type builder, params Type[] parameters)
    {
        var methods = typeof(LocalStackResourceBuilderExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => string.Equals(method.Name, name, StringComparison.Ordinal)).ToArray();
        await Assert.That(methods).HasSingleItem();
        var method = methods.Single();
        await Assert.That(method.GetParameters().Select(parameter => parameter.ParameterType))
            .IsEquivalentTo([builder, .. parameters], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(method.ReturnType).IsEqualTo(builder);
        await Assert.That(method.GetCustomAttribute<ExtensionAttribute>()).IsNotNull();
        await Assert.That(method.GetCustomAttribute<ObsoleteAttribute>()).IsNull();
    }

    private static IEnumerable<MethodInfo> PublicAddLocalStackMethods()
        => typeof(LocalStackResourceBuilderExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => string.Equals(method.Name, nameof(LocalStackResourceBuilderExtensions.AddLocalStack), StringComparison.Ordinal));

}
