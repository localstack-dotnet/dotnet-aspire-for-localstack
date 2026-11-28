namespace Aspire.Hosting.LocalStack.Unit.Tests.Core;

public class PublicApiCompatibilityTests
{
    private static readonly Type BuilderType = typeof(IDistributedApplicationBuilder);
    private static readonly Type StringType = typeof(string);
    private static readonly Type LegacyOptionsType = typeof(ILocalStackOptions);
    private static readonly Type AwsConfigType = typeof(IAWSSDKConfig);
    private static readonly Type ContainerCallbackType = typeof(Action<LocalStackContainerOptions>);
    private static readonly Type HostingCallbackType = typeof(Action<LocalStackHostingOptions>);

    [Test]
    public async Task AddLocalStack_Should_Remove_Released_AllOptional_ClientOptions_Overload()
    {
        var method = FindPublicAddLocalStack(
            BuilderType,
            StringType,
            LegacyOptionsType,
            AwsConfigType,
            ContainerCallbackType);

        await Assert.That(method).IsNull();
    }

    [Test]
    public async Task AddLocalStack_Should_Expose_Approved_PackageOwned_Overload_Metadata()
    {
        await Assert.That(FindPublicAddLocalStack(BuilderType)).IsNotNull();
        await Assert.That(FindPublicAddLocalStack(BuilderType, StringType)).IsNotNull();
        await Assert.That(FindPublicAddLocalStack(BuilderType, StringType, AwsConfigType)).IsNotNull();
        await Assert.That(FindPublicAddLocalStack(BuilderType, StringType, AwsConfigType, ContainerCallbackType)).IsNotNull();

        var explicitCallbackOverload = FindPublicAddLocalStack(
            BuilderType,
            StringType,
            AwsConfigType,
            HostingCallbackType,
            ContainerCallbackType);

        await Assert.That(explicitCallbackOverload).IsNotNull();
        await Assert.That(explicitCallbackOverload!.GetParameters()[4].IsOptional).IsTrue();
        var nullability = new NullabilityInfoContext().Create(explicitCallbackOverload.GetParameters()[3]);
        await Assert.That(nullability.ReadState).IsEqualTo(NullabilityState.Nullable);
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
    public async Task UseLocalStack_Should_Remain_NonObsolete()
    {
        var method = typeof(LocalStackResourceBuilderExtensions).GetMethod(
            nameof(LocalStackResourceBuilderExtensions.UseLocalStack),
            BindingFlags.Public | BindingFlags.Static,
            [typeof(IDistributedApplicationBuilder), typeof(IResourceBuilder<ILocalStackResource>)]);

        await Assert.That(method).IsNotNull();
        await Assert.That(method!.GetCustomAttribute<ObsoleteAttribute>()).IsNull();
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
        await Assert.That(typeof(ILocalStackResource).GetProperty("Options")).IsNull();
        await Assert.That(factory).IsNull();
        await Assert.That(typeof(LocalStackResource).Assembly.GetType(
            "Aspire.Hosting.LocalStack.Configuration.LocalStackConfigurationExtensions")).IsNull();
    }

    [Test]
    public async Task AwsService_Should_Remain_NonObsolete()
    {
        await Assert.That(typeof(AwsService).GetCustomAttribute<ObsoleteAttribute>()).IsNull();
    }

    [Test]
    public async Task Runtime_Preset_Should_Be_An_Additive_Options_Extension()
    {
        var method = typeof(LocalStackContainerOptionsExtensions).GetMethod(
            nameof(LocalStackContainerOptionsExtensions.WithLegacy),
            BindingFlags.Public | BindingFlags.Static,
            [typeof(LocalStackContainerOptions), typeof(bool)]);

        await Assert.That(method).IsNotNull();
        await Assert.That(method!.ReturnType).IsEqualTo(typeof(LocalStackContainerOptions));
        await Assert.That(method.GetParameters()[1].IsOptional).IsTrue();
        await Assert.That(method.GetParameters()[1].DefaultValue is true).IsTrue();
        await Assert.That(method.GetCustomAttribute<ObsoleteAttribute>()).IsNull();
    }

    [Test]
    public async Task Activation_Input_Should_Be_Additive_Options_Overloads()
    {
        var extensionType = typeof(LocalStackContainerOptionsExtensions);
        var literal = extensionType.GetMethod(nameof(LocalStackContainerOptionsExtensions.WithAuthToken),
            BindingFlags.Public | BindingFlags.Static, [typeof(LocalStackContainerOptions), typeof(string)]);
        var parameter = extensionType.GetMethod(nameof(LocalStackContainerOptionsExtensions.WithAuthToken),
            BindingFlags.Public | BindingFlags.Static,
            [typeof(LocalStackContainerOptions), typeof(IResourceBuilder<ParameterResource>)]);

        await Assert.That(literal).IsNotNull();
        await Assert.That(parameter).IsNotNull();
        await Assert.That(literal!.ReturnType).IsEqualTo(typeof(LocalStackContainerOptions));
        await Assert.That(parameter!.ReturnType).IsEqualTo(typeof(LocalStackContainerOptions));
    }

    private static MethodInfo? FindPublicAddLocalStack(params Type[] parameterTypes)
        => typeof(LocalStackResourceBuilderExtensions).GetMethod(
            nameof(LocalStackResourceBuilderExtensions.AddLocalStack),
            BindingFlags.Public | BindingFlags.Static,
            parameterTypes);

    private static IEnumerable<MethodInfo> PublicAddLocalStackMethods()
        => typeof(LocalStackResourceBuilderExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => string.Equals(method.Name, nameof(LocalStackResourceBuilderExtensions.AddLocalStack), StringComparison.Ordinal));

}
