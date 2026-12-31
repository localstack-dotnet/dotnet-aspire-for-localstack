using Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class EmulatorAwsFilesTests
{
    internal const string Command = "--write-aws-files";
    private const int Starts = 200;

    [Test]
    public async Task Two_AppHosts_Can_Start_At_The_Same_Moment()
    {
        var root = Directory.CreateTempSubdirectory("aws-files-");
        try
        {
            var failed = await Task.WhenAll(RunAsync("first", "second"), RunAsync("second", "first"));

            await Assert.That(failed.Sum()).IsEqualTo(0).Because($"both processes start {Starts} times");
        }
        finally
        {
            root.Delete(recursive: true);
        }

        Task<int> RunAsync(string self, string other)
        {
            var start = CdkBootstrapProvisioningProcess.CreateStartInfo(Command);
            start.ArgumentList.Add(root.FullName);
            start.ArgumentList.Add(self);
            start.ArgumentList.Add(other);
            // The child starts without the environment of the test. Without these, Windows takes its own folder for temporary files.
            start.Environment["TEMP"] = start.Environment["TMP"] = root.FullName;
            return CdkBootstrapProvisioningProcess.RunToExitAsync(start, TimeSpan.FromSeconds(90));
        }
    }

    /// <summary>The exit code is the number of starts that failed. Each start has a clean folder and waits for the other process, so that both write at the same moment.</summary>
    internal static async Task<int> WriteInChildAsync(string root, string self, string other)
    {
        var failed = 0;
        for (var start = 0; start < Starts; start++)
        {
            var builder = TestApplicationBuilder.CreateBuilder([]);
            builder.Configuration["Aspire:Store:Path"] = Path.Combine(root, $"{start}");
            await using var app = builder.Build();
            await File.WriteAllTextAsync(Path.Combine(root, $"{self}-{start}"), string.Empty);
            while (!File.Exists(Path.Combine(root, $"{other}-{start}")))
            {
                await Task.Yield();
            }

            // The process that sees the other one first is too early. Both go on at the same tick of the clock.
            var moment = Moment();
            while (Moment() == moment)
            {
                await Task.Yield();
            }

            try
            {
                await EmulatorAwsFiles.WriteAsync(
                    new EnvironmentCallbackContext(builder.ExecutionContext, new ExecutableResource("worker", "not-run", ".")),
                    new AwsEmulatorIdentity("eu-central-1", "synthetic-id", "synthetic-key", SessionToken: null));
            }
            catch (IOException)
            {
                failed++;
            }
        }

        return failed;

        static long Moment() => TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds() / 20;
    }
}
