using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Container;

public sealed class LocalStackLogLevelTests
{
    private static readonly HashSet<string> LocalStack414LogLevels =
    [
        with(StringComparer.Ordinal),
        "trace-internal",
        "trace",
        "debug",
        "info",
        "warn",
        "error",
        "warning",
    ];

    [Test]
    [Arguments(LogLevel.Trace, "trace")]
    [Arguments(LogLevel.Debug, "debug")]
    [Arguments(LogLevel.Information, "info")]
    [Arguments(LogLevel.Warning, "warn")]
    [Arguments(LogLevel.Error, "error")]
    public async Task WithLogLevel_Emits_The_Expected_Native_Level_Accepted_By_LocalStack_4_14(
        LogLevel logLevel, string expectedValue)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack()
            .WithEnvironment("LS_LOG", "trace-internal")
            .WithLogLevel(logLevel);
        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(
            localStack.Resource, builder.ExecutionContext, localStack.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables["LS_LOG"]).IsEqualTo(expectedValue);
        await Assert.That(LocalStack414LogLevels).Contains(variables["LS_LOG"]);
    }

    [Test]
    [Arguments(LogLevel.Critical)]
    [Arguments(LogLevel.None)]
    [Arguments((LogLevel)999)]
    [Arguments((LogLevel)(-1))]
    public async Task WithLogLevel_Rejects_Unsupported_And_Undefined_LogLevels(LogLevel unsupported)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        var localStack = builder.AddLocalStack();

        var error = await Assert.That(() => localStack.WithLogLevel(unsupported)).ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(error!.ParamName).IsEqualTo("level");
        await Assert.That(error.ActualValue).IsEqualTo(unsupported);
        await Assert.That(error.Message).Contains($"'{unsupported}'");
    }
}
