using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

/// <summary>An AWS and an Azure emulator in one AppHost. Neither changes what the other one does to an app.</summary>
public sealed class AwsAndAzureEmulatorTests
{
    private const string RandomPerRun = "IDENTITY_HEADER";

    /// <summary>Every pair once, and every vendor once in each order: the order decides whose callbacks run last.</summary>
    [Test]
    [Arguments("localstack", "floci", true)]
    [Arguments("floci", "floci", false)]
    [Arguments("floci", "localstack", true)]
    [Arguments("localstack", "localstack", false)]
    public async Task An_App_Gets_The_Settings_Of_Each_Cloud_As_If_It_Were_Alone(string aws, string azure, bool awsFirst)
    {
        var neither = await EvaluateAppsAsync(aws, azure, awsFirst, awsEnabled: false, azureEnabled: false);
        var onlyAws = await EvaluateAppsAsync(aws, azure, awsFirst, awsEnabled: true, azureEnabled: false);
        var onlyAzure = await EvaluateAppsAsync(aws, azure, awsFirst, awsEnabled: false, azureEnabled: true);
        var both = await EvaluateAppsAsync(aws, azure, awsFirst, awsEnabled: true, azureEnabled: true);

        foreach (var app in both.Keys)
        {
            var fromAws = onlyAws[app].Except(neither[app]).ToArray();
            var fromAzure = onlyAzure[app].Except(neither[app]).ToArray();
            var expected = neither[app].ToDictionary(StringComparer.Ordinal);
            foreach (var (key, value) in fromAws.Concat(fromAzure))
            {
                expected[key] = value;
            }

            await Assert.That(both[app]).IsEquivalentTo(expected, CollectionOrdering.Any);
            // Without these, an app that no emulator touches would pass too.
            await Assert.That(fromAws.Length > 0).IsEqualTo(app is not "container-with-blobs");
            await Assert.That(fromAzure.Length > 0).IsEqualTo(app is not "program-without-reference");
            // The cloud without an emulator can be the real one, so its settings stay as the AppHost wrote them.
            await Assert.That(onlyAws[app].Where(static setting => !IsForAws(setting.Key)))
                .IsEquivalentTo(neither[app].Where(static setting => !IsForAws(setting.Key)), CollectionOrdering.Any);
            await Assert.That(onlyAzure[app].Where(static setting => IsForAws(setting.Key)))
                .IsEquivalentTo(neither[app].Where(static setting => IsForAws(setting.Key)), CollectionOrdering.Any);
        }
    }

    /// <summary>The same four apps in every AppHost. A disabled emulator is declared too, as in an AppHost of a user.</summary>
    private static async Task<Dictionary<string, Dictionary<string, string>>> EvaluateAppsAsync(
        string aws, string azure, bool awsFirst, bool awsEnabled, bool azureEnabled)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        Action[] declarations = [() => AddAws(builder, aws, awsEnabled), () => AddAzure(builder, azure, azureEnabled)];
        foreach (var declare in awsFirst ? declarations : declarations.Reverse())
        {
            declare();
        }

        var stack = builder.AddAWSCloudFormationTemplate("stack", "not-read.template");
        var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
        IResource[] apps =
        [
            builder.AddExecutable("program-with-blobs", "app", ".").WithReference(blobs).Resource,
            builder.AddExecutable("program-without-reference", "app", ".").Resource,
            builder.AddContainer("container-with-blobs", "app").WithReference(blobs).WithEnvironment("AWS_REGION", "eu-west-1").Resource,
            builder.AddContainer("container-with-both", "app").WithReference(blobs).WithAwsConnectionStyle(AwsConnectionStyle.AwsSdk).Resource,
        ];

        await using var host = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(host);

        // A stack that waits for the emulator is deployed there. An Azure resource that is not adopted goes to Azure with Aspire's own login.
        await Assert.That(stack.Resource.HasAnnotationOfType<WaitAnnotation>()).IsEqualTo(awsEnabled);
        await Assert.That(AzureModelClassifier.IsAdopted(blobs.Resource.Parent)).IsEqualTo(azureEnabled);
        await Assert.That(host.Services.GetRequiredService<ITokenCredentialProvider>() is AzureSyntheticCredentialProvider).IsEqualTo(azureEnabled);
        await Assert.That(host.Services.GetRequiredService<Pipelines.IDeploymentStateManager>() is LocalDeploymentState).IsEqualTo(azureEnabled);
        await Assert.That(builder.Configuration["Azure:SubscriptionId"] is not null).IsEqualTo(azureEnabled);

        var settings = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var app in apps)
        {
            var context = new EnvironmentCallbackContext(builder.ExecutionContext, app);
            foreach (var callback in app.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray())
            {
                await callback.Callback(context);
            }

            settings[app.Name] = context.EnvironmentVariables.ToDictionary(
                static variable => variable.Key,
                static variable => variable.Key is RandomPerRun ? string.Empty : Describe(variable.Value),
                StringComparer.Ordinal);
        }

        return settings;
    }

    private static bool IsForAws(string setting) => setting.StartsWith("AWS", StringComparison.Ordinal) || setting.StartsWith("LocalStack__", StringComparison.Ordinal);

    private static void AddAws(IDistributedApplicationBuilder builder, string vendor, bool enabled)
    {
        if (vendor is "floci")
        {
            builder.AddFlociForAws("aws", options => options.WithEnabled(enabled));
        }
        else
        {
            builder.AddLocalStack("aws", options => options.WithEnabled(enabled));
        }
    }

    private static void AddAzure(IDistributedApplicationBuilder builder, string vendor, bool enabled)
    {
        if (vendor is "floci")
        {
            builder.AddFlociForAzure("azure", options => options.WithEnabled(enabled));
        }
        else
        {
            builder.AddLocalStackForAzure("azure", options => options.WithEnabled(enabled));
        }
    }

    private static string Describe(object value) =>
        value is IManifestExpressionProvider expression ? expression.ValueExpression : value.ToString() ?? string.Empty;
}
