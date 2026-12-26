namespace Aspire.Hosting.LocalStack.Integration.Tests.LocalStack;

public sealed class ManifestActivationTests
{
    /// <summary>One Node process serves every CDK stack of the test host, and two stacks that start it at once break it for all later ones.</summary>
    [Test]
    [NotInParallel("IntegrationTests")]
    public async Task Cdk_Stack_Is_Published_Without_The_Local_Bootstrap()
    {
        var directory = Directory.CreateTempSubdirectory("localstack-bootstrap-manifest-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var path = Path.Combine(directory.FullName, "manifest.json");
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--publisher", "manifest", "--output-path", path],
                ProjectDirectory = directory.FullName,
                DisableDashboard = true,
            });
            await Assert.That(builder.ExecutionContext.IsPublishMode).IsTrue();
            builder.AddLocalStack("localstack", options => options.WithEnabled(true)).WithLegacyRuntime();
            builder.AddAWSCDKStack("stack");
            await using var app = builder.Build();

            await app.RunAsync(deadline.Token);

            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(path, deadline.Token));
            var resources = manifest.RootElement.GetProperty("resources");
            await Assert.That(resources.TryGetProperty("stack", out _)).IsTrue();
            await Assert.That(resources.TryGetProperty("CDKBootstrap", out _)).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Activation_Parameter_Is_Not_In_The_Published_Manifest()
    {
        var directory = Directory.CreateTempSubdirectory("localstack-manifest-");
        try
        {
            var path = Path.Combine(directory.FullName, "manifest.json");
            var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
            {
                Args = ["--publisher", "manifest", "--output-path", path],
                ProjectDirectory = directory.FullName,
                DisableDashboard = true,
            });
            await Assert.That(builder.ExecutionContext.IsPublishMode).IsTrue();
            builder.AddParameter("visible-input", "non-sensitive-control", publishValueAsDefault: true);
            builder.Configuration["LOCALSTACK_AUTH_TOKEN"] = "probe-manifest-secret";
            builder.AddLocalStack("localstack", options => options.WithEnabled(true));
            await using var app = builder.Build();
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            await app.RunAsync(cancellation.Token);
            var json = await File.ReadAllTextAsync(path, cancellation.Token);
            using var document = JsonDocument.Parse(json);
            var resources = document.RootElement.GetProperty("resources");

            await Assert.That(json).DoesNotContain("probe-manifest-secret");
            await Assert.That(resources.TryGetProperty("localstack", out _)).IsFalse();
            await Assert.That(resources.TryGetProperty("localstack-auth-token", out _)).IsFalse();
            await Assert.That(resources.TryGetProperty("visible-input", out _)).IsTrue();
            await Assert.That(builder.Resources.OfType<ParameterResource>().Count()).IsEqualTo(1);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
