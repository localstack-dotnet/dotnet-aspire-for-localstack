using Aspire.Hosting.Dotnet;
using Aspire.Hosting.LocalStack.Ats;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Ats;

public sealed class LocalStackAtsExportTests
{
    private const string ProjectName = "test-project";

    [Test]
    public async Task AddLocalStackForPolyglot_Null_Options_Keeps_Bound_Configuration()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(builder);

        var localStack = builder.AddLocalStackForPolyglot("localstack", options: null);

        await AssertBoundValuesAsync(localStack.Resource);
    }

    [Test]
    public async Task AddLocalStackForPolyglot_Empty_Dto_Keeps_All_Bound_Configuration_Values()
    {
        var enabledBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(enabledBuilder);

        var enabledLocalStack = enabledBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions());

        await AssertBoundValuesAsync(enabledLocalStack.Resource);

        var disabledBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(disabledBuilder, enabled: false);

        var disabledLocalStack = disabledBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions());

        await Assert.That(disabledLocalStack.Resource.IsEnabled).IsFalse();
        await Assert.That(disabledBuilder.Resources.OfType<LocalStackResource>()).IsEmpty();
    }

    [Test]
    public async Task AddLocalStackForPolyglot_Enabled_Property_Overrides_Bound_Configuration_Both_Ways()
    {
        var disableBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(disableBuilder, enabled: true);

        var disabled = disableBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { Enabled = false });

        await Assert.That(disabled.Resource.IsEnabled).IsFalse();
        await Assert.That(disableBuilder.Resources.OfType<LocalStackResource>()).IsEmpty();

        var enableBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(enableBuilder, enabled: false);

        var enabled = enableBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { Enabled = true });

        await Assert.That(enabled.Resource.IsEnabled).IsTrue();
        await Assert.That(enableBuilder.Resources).Contains(enabled.Resource);
        await AssertBoundValuesAsync(enabled.Resource);
    }

    [Test]
    public async Task AddLocalStackForPolyglot_Each_Supplied_Property_Overrides_Only_That_Property()
    {
        var regionBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(regionBuilder);
        var regionResource = regionBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { Region = "ap-southeast-2" }).Resource;
        await Assert.That(regionResource.Identity.Region).IsEqualTo("ap-southeast-2");
        await Assert.That(regionResource.Identity.AccessKeyId).IsEqualTo("cfg-access");
        await Assert.That(regionResource.Identity.SecretAccessKey).IsEqualTo("cfg-secret");
        await Assert.That(regionResource.Identity.SessionToken).IsEqualTo("cfg-token");
        await Assert.That(((IAwsEmulatorBackend)regionResource).ConnectionStyle).IsEqualTo(AwsConnectionStyle.AwsSdk);

        var accessKeyBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(accessKeyBuilder);
        var accessKeyResource = accessKeyBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { AccessKeyId = "guest-access" }).Resource;
        await Assert.That(accessKeyResource.Identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(accessKeyResource.Identity.AccessKeyId).IsEqualTo("guest-access");
        await Assert.That(accessKeyResource.Identity.SecretAccessKey).IsEqualTo("cfg-secret");
        await Assert.That(accessKeyResource.Identity.SessionToken).IsEqualTo("cfg-token");
        await Assert.That(((IAwsEmulatorBackend)accessKeyResource).ConnectionStyle).IsEqualTo(AwsConnectionStyle.AwsSdk);

        var secretKeyBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(secretKeyBuilder);
        var secretKeyResource = secretKeyBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { SecretAccessKey = "guest-secret" }).Resource;
        await Assert.That(secretKeyResource.Identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(secretKeyResource.Identity.AccessKeyId).IsEqualTo("cfg-access");
        await Assert.That(secretKeyResource.Identity.SecretAccessKey).IsEqualTo("guest-secret");
        await Assert.That(secretKeyResource.Identity.SessionToken).IsEqualTo("cfg-token");
        await Assert.That(((IAwsEmulatorBackend)secretKeyResource).ConnectionStyle).IsEqualTo(AwsConnectionStyle.AwsSdk);

        var sessionTokenBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(sessionTokenBuilder);
        var sessionTokenResource = sessionTokenBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { SessionToken = "guest-token" }).Resource;
        await Assert.That(sessionTokenResource.Identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(sessionTokenResource.Identity.AccessKeyId).IsEqualTo("cfg-access");
        await Assert.That(sessionTokenResource.Identity.SecretAccessKey).IsEqualTo("cfg-secret");
        await Assert.That(sessionTokenResource.Identity.SessionToken).IsEqualTo("guest-token");
        await Assert.That(((IAwsEmulatorBackend)sessionTokenResource).ConnectionStyle).IsEqualTo(AwsConnectionStyle.AwsSdk);

        var styleBuilder = TestApplicationBuilder.CreateBuilder([]);
        ConfigureBoundLocalStackOptions(styleBuilder);
        var styleResource = styleBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { ConnectionStyle = AwsConnectionStyle.Contained }).Resource;
        await Assert.That(styleResource.Identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(styleResource.Identity.AccessKeyId).IsEqualTo("cfg-access");
        await Assert.That(styleResource.Identity.SecretAccessKey).IsEqualTo("cfg-secret");
        await Assert.That(styleResource.Identity.SessionToken).IsEqualTo("cfg-token");
        await Assert.That(((IAwsEmulatorBackend)styleResource).ConnectionStyle).IsEqualTo(AwsConnectionStyle.Contained);
    }

    [Test]
    public async Task AddLocalStackForPolyglot_Validates_Blank_Guest_Values_When_Enabled_And_Skips_When_Disabled()
    {
        var enabledBuilder = TestApplicationBuilder.CreateBuilder([]);
        var error = await Assert.That(() => enabledBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { Region = " " }))
            .ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains(nameof(LocalStackHostingOptions.Region));

        var disabledBuilder = TestApplicationBuilder.CreateBuilder([]);
        var disabled = disabledBuilder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { Enabled = false, Region = " ", AccessKeyId = "" });
        await Assert.That(disabled.Resource.IsEnabled).IsFalse();
        await Assert.That(disabledBuilder.Resources.OfType<LocalStackResource>()).IsEmpty();
    }

    [Test]
    [Arguments(typeof(LocalStackOptions), typeof(LocalStackHostingOptions))]
    [Arguments(typeof(FlociAwsOptions), typeof(FlociAwsHostingOptions))]
    public async Task Options_Dto_Properties_Are_All_Nullable_Init_Only_And_Match_Hosting_Options(Type dtoType, Type optionsType)
    {
        await Assert.That(dtoType.GetCustomAttribute<AspireDtoAttribute>()).IsNotNull();

        var expectedNames = optionsType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(static property => property.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        var dtoProperties = dtoType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(static property => property.Name, StringComparer.Ordinal)
            .ToArray();

        await Assert.That(dtoProperties.Select(static property => property.Name))
            .IsEquivalentTo(expectedNames, TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var nullability = new NullabilityInfoContext();
        foreach (var property in dtoProperties)
        {
            await Assert.That(property.SetMethod).IsNotNull();
            var requiredModifiers = property.SetMethod!.ReturnParameter.GetRequiredCustomModifiers();
            await Assert.That(requiredModifiers).Contains(typeof(IsExternalInit));

            var isNullable = Nullable.GetUnderlyingType(property.PropertyType) is not null
                || nullability.Create(property).ReadState == NullabilityState.Nullable;
            await Assert.That(isNullable).IsTrue();
        }
    }

    [Test]
    public async Task Floci_Options_Override_Only_Supplied_Values_And_Match_The_CSharp_Callback()
    {
        var polyglotBuilder = TestApplicationBuilder.CreateBuilder([]);
        var callbackBuilder = TestApplicationBuilder.CreateBuilder([]);
        foreach (var builder in new[] { polyglotBuilder, callbackBuilder })
        {
            builder.Configuration["Aspire:Hosting:Floci:Aws:Enabled"] = "false";
            builder.Configuration["Aspire:Hosting:Floci:Aws:Region"] = "eu-west-1";
            builder.Configuration["Aspire:Hosting:Floci:Aws:AccessKeyId"] = "bound-access";
            builder.Configuration["Aspire:Hosting:Floci:Aws:SessionToken"] = "bound-session";
        }

        var polyglot = polyglotBuilder.AddFlociForAwsForPolyglot("floci", new FlociAwsOptions
        {
            Enabled = true,
            SecretAccessKey = "override-secret",
            ConnectionStyle = AwsConnectionStyle.Contained,
        }).Resource;
        var callback = callbackBuilder.AddFlociForAws("floci", options =>
        {
            options.Enabled = true;
            options.SecretAccessKey = "override-secret";
            options.ConnectionStyle = AwsConnectionStyle.Contained;
        }).Resource;

        await Assert.That(polyglotBuilder.Resources).Contains(polyglot);
        await Assert.That(polyglot.IsEnabled).IsTrue();
        await Assert.That(polyglot.Identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(polyglot.Identity.AccessKeyId).IsEqualTo("bound-access");
        await Assert.That(polyglot.Identity.SecretAccessKey).IsEqualTo("override-secret");
        await Assert.That(polyglot.Identity.SessionToken).IsEqualTo("bound-session");
        await Assert.That(((IAwsEmulatorBackend)polyglot).ConnectionStyle).IsEqualTo(AwsConnectionStyle.Contained);
        await Assert.That(polyglot.Identity).IsEqualTo(callback.Identity);
        await Assert.That(((IAwsEmulatorBackend)polyglot).ConnectionStyle).IsEqualTo(((IAwsEmulatorBackend)callback).ConnectionStyle);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Floci_Uses_Core_WithReference_Dispatch_Only_When_Enabled(bool enabled)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var floci = builder.AddFlociForAwsForPolyglot("floci", new FlociAwsOptions { Enabled = enabled });
        var project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());

        var result = InvokeCorePolyglotWithReference(project, floci);
        InvokeCorePolyglotWithReference(project, floci);

        await Assert.That(result).IsSameReferenceAs(project);
        var references = project.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()
            .Select(static annotation => annotation.Emulator.Name);
        string[] expectedNames = enabled ? ["floci"] : [];
        await Assert.That(references).IsEquivalentTo(expectedNames, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task TryWithReference_Accepts_WaitCapable_Workload_And_Dispatches_Through_Core_Polyglot_WithReference()
    {
        await using var app = TestApplicationBuilder.Create(builder =>
        {
            var localStack = builder.AddLocalStack("localstack");
            var project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());

            var result = InvokeCorePolyglotWithReference(project, localStack);
            if (!ReferenceEquals(result, project))
            {
                throw new InvalidOperationException("Core polyglot withReference did not return the destination builder.");
            }

            InvokeCorePolyglotWithReference(project, localStack);
        });

        var localStack = app.GetResource<LocalStackResource>("localstack");
        var project = app.GetResource<DotnetProjectResource>(ProjectName);

        await project.ShouldWaitFor(localStack);
        await Assert.That(project.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).HasSingleItem();
        await Assert.That(project.Annotations.OfType<CloudEmulatorReferenceAnnotation>().Single().Emulator).IsSameReferenceAs(localStack);
        await Assert.That(project.Annotations.OfType<ResourceRelationshipAnnotation>().Count(relationship =>
            ReferenceEquals(relationship.Resource, localStack) && string.Equals(relationship.Type, "Reference", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task TryWithReference_Is_NoOp_When_LocalStack_Is_Disabled()
    {
        IResourceBuilder<DotnetProjectResource>? project = null;
        IResourceBuilder<DotnetProjectResource>? result = null;
        await using var app = TestApplicationBuilder.Create(builder =>
        {
            var localStack = builder.AddLocalStackForPolyglot("localstack", new LocalStackOptions { Enabled = false });
            project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());
            result = TryLocalStackWithReference(project, localStack);
        });

        await Assert.That(result).IsSameReferenceAs(project);
        await Assert.That(app.HasResource<LocalStackResource>("localstack")).IsFalse();
        await Assert.That(project!.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).IsEmpty();
        await Assert.That(project.Resource.Annotations.OfType<WaitAnnotation>().Any(wait => wait.Resource is LocalStackResource)).IsFalse();
        await Assert.That(project.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Any(relationship => relationship.Resource is LocalStackResource)).IsFalse();
    }

    [Test]
    public async Task TryWithReference_Returns_Null_For_Non_LocalStack_Source()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack("localstack");
        var other = builder.AddContainer("other", "busybox");
        var project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());

        var projectResult = TryLocalStackWithReference(project, other);
        var localStackResult = TryLocalStackWithReference(localStack, other);

        await Assert.That(projectResult).IsNull();
        await Assert.That(localStackResult).IsNull();
        await Assert.That(project.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).IsEmpty();
        await Assert.That(localStack.Resource.Annotations.OfType<CloudEmulatorReferenceAnnotation>()).IsEmpty();
    }

    [Test]
    public async Task TryWithReference_Rejects_Unsupported_Options_And_Destination_Without_Wait_Support()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack("localstack");
        var project = builder.AddDotnetProject(ProjectName, TestDataBuilders.GetTestProjectPath());
        var nonWaitDestination = builder.AddResource(new EnvironmentOnlyResource("env-only"));

        var connectionNameError = await Assert.That(() => TryLocalStackWithReference(project, localStack, connectionName: "custom"))
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(connectionNameError!.Message).IsEqualTo("Reference names are not supported for LocalStack resources.");

        var optionalError = await Assert.That(() => TryLocalStackWithReference(project, localStack, optional: true))
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(optionalError!.Message).IsEqualTo("Optional references are not supported for LocalStack resources.");

        var nameError = await Assert.That(() => TryLocalStackWithReference(project, localStack, name: "svc"))
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(nameError!.Message).IsEqualTo("Named service references are not supported for LocalStack resources.");

        var destinationError = await Assert.That(() => TryLocalStackWithReference(nonWaitDestination, localStack))
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(destinationError!.Message)
            .IsEqualTo("The resource 'env-only' cannot reference LocalStack because it does not support waiting for dependencies.");

        await Assert.That(() => TryLocalStackWithReference<DotnetProjectResource>(null!, localStack)).ThrowsExactly<ArgumentNullException>();
        await Assert.That(() => TryLocalStackWithReference(project, null!)).ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task Ats_Export_Surface_Matches_Expected_Types_Methods_And_Ignores()
    {
        var assembly = typeof(LocalStackResource).Assembly;
        var allTypes = assembly.GetTypes();

        var exportedTypes = allTypes
            .Where(static type => type.GetCustomAttribute<AspireExportAttribute>() is not null)
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(exportedTypes).IsEquivalentTo([typeof(FlociAwsResource), typeof(LocalStackResource)], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var resourceExport = typeof(LocalStackResource).GetCustomAttribute<AspireExportAttribute>();
        await Assert.That(resourceExport).IsNotNull();
        await Assert.That(resourceExport!.ExposeProperties).IsTrue();
        await Assert.That(resourceExport.ExposeMethods).IsFalse();

        var resourceProperties = typeof(LocalStackResource)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(static property => property.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(resourceProperties).IsEquivalentTo(["IsEnabled", "PrimaryEndpoint"], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var dtoTypes = allTypes
            .Where(static type => type.GetCustomAttribute<AspireDtoAttribute>() is not null)
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(dtoTypes).IsEquivalentTo([typeof(FlociAwsOptions), typeof(LocalStackOptions)], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var exportedMethods = allTypes
            .SelectMany(static type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(static method => method.GetCustomAttribute<AspireExportAttribute>() is not null)
            .Select(static method => $"{method.DeclaringType!.Name}.{method.Name}:{method.GetCustomAttribute<AspireExportAttribute>()!.Id ?? "<convention>"}")
            .OrderBy(static entry => entry, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(exportedMethods).IsEquivalentTo(
        [
            "AwsConnectionStyleExtensions.WithAwsConnectionStyle:<convention>",
            "FlociAwsResourceBuilderExtensions.AddFlociForAwsForPolyglot:addFlociForAws",
            "FlociAwsResourceBuilderExtensions.WithDataVolume:withFlociDataVolume",
            "FlociAwsResourceBuilderExtensions.WithDockerSocket:withFlociDockerSocket",
            "FlociAwsResourceBuilderExtensions.WithEagerServices:withFlociEagerServices",
            "FlociAwsResourceBuilderExtensions.WithLogLevel:withFlociLogLevel",
            "FlociAwsResourceBuilderExtensions.WithReference:withFlociAwsSdkConfigReference",
            "LocalStackResourceBuilderExtensions.AddLocalStackForPolyglot:addLocalStack",
            "LocalStackResourceBuilderExtensions.WithAuthToken:<convention>",
            "LocalStackResourceBuilderExtensions.WithDockerSocket:<convention>",
            "LocalStackResourceBuilderExtensions.WithEagerServices:<convention>",
            "LocalStackResourceBuilderExtensions.WithLegacyRuntime:<convention>",
            "LocalStackResourceBuilderExtensions.WithLogLevel:<convention>",
            "LocalStackResourceBuilderExtensions.WithReference:withAWSSDKConfigReference",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var ignoredMethods = allTypes
            .SelectMany(static type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(static method => method.GetCustomAttribute<AspireExportIgnoreAttribute>() is not null)
            .Select(static method => $"{method.DeclaringType!.Name}.{method.Name}({string.Join(',', method.GetParameters().Select(static p => p.Name))})")
            .OrderBy(static entry => entry, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(ignoredMethods).IsEquivalentTo(
        [
            "FlociAwsResourceBuilderExtensions.AddFlociForAws(builder,name,configure)",
            "FlociAwsResourceBuilderExtensions.WithReference(builder,emulator)",
            "LocalStackResourceBuilderExtensions.AddLocalStack(builder,name,configure)",
            "LocalStackResourceBuilderExtensions.WithReference(builder,emulator)",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    private static void ConfigureBoundLocalStackOptions(IDistributedApplicationBuilder builder, bool enabled = true)
    {
        builder.Configuration["Aspire:Hosting:LocalStack:Enabled"] = enabled ? "true" : "false";
        builder.Configuration["Aspire:Hosting:LocalStack:Region"] = "eu-west-1";
        builder.Configuration["Aspire:Hosting:LocalStack:AccessKeyId"] = "cfg-access";
        builder.Configuration["Aspire:Hosting:LocalStack:SecretAccessKey"] = "cfg-secret";
        builder.Configuration["Aspire:Hosting:LocalStack:SessionToken"] = "cfg-token";
        builder.Configuration["Aspire:Hosting:LocalStack:ConnectionStyle"] = nameof(AwsConnectionStyle.AwsSdk);
    }

    private static async Task AssertBoundValuesAsync(LocalStackResource resource)
    {
        await Assert.That(resource.IsEnabled).IsTrue();
        await Assert.That(resource.Identity.Region).IsEqualTo("eu-west-1");
        await Assert.That(resource.Identity.AccessKeyId).IsEqualTo("cfg-access");
        await Assert.That(resource.Identity.SecretAccessKey).IsEqualTo("cfg-secret");
        await Assert.That(resource.Identity.SessionToken).IsEqualTo("cfg-token");
        await Assert.That(((IAwsEmulatorBackend)resource).ConnectionStyle).IsEqualTo(AwsConnectionStyle.AwsSdk);
    }

    private static IResourceBuilder<TDestination>? TryLocalStackWithReference<TDestination>(
        IResourceBuilder<TDestination> builder,
        IResourceBuilder<IResource> source,
        string? connectionName = null,
        bool optional = false,
        string? name = null)
        where TDestination : IResourceWithEnvironment
        => DispatchTryWithReference<LocalStackResource, TDestination>(builder, source, connectionName, optional, name);

    private static IResourceBuilder<TDestination>? DispatchTryWithReference<TCustom, TDestination>(
        IResourceBuilder<TDestination> builder,
        IResourceBuilder<IResource> source,
        string? connectionName,
        bool optional,
        string? name)
        where TCustom : IResource, IResourceWithCustomWithReference<TCustom>
        where TDestination : IResourceWithEnvironment
        => TCustom.TryWithReference(builder, source, connectionName, optional, name);

    private static IResourceBuilder<TDestination> InvokeCorePolyglotWithReference<TDestination>(
        IResourceBuilder<TDestination> builder,
        object source,
        string? connectionName = null,
        bool optional = false,
        string? name = null)
        where TDestination : IResourceWithEnvironment
    {
        var method = typeof(ResourceBuilderExtensions)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(static candidate =>
                string.Equals(candidate.Name, nameof(ResourceBuilderExtensions.WithReference), StringComparison.Ordinal)
                && candidate.IsGenericMethodDefinition
                && candidate.GetParameters() is [_, { ParameterType: var second }, _, _, _]
                && second == typeof(object));

        return (IResourceBuilder<TDestination>)method
            .MakeGenericMethod(typeof(TDestination))
            .Invoke(null, [builder, source, connectionName, optional, name])!;
    }

    private sealed class EnvironmentOnlyResource(string name) : Resource(name), IResourceWithEnvironment;
}
