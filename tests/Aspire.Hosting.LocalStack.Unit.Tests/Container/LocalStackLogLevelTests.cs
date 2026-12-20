using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Container;

public class LocalStackLogLevelTests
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
    public async Task ToEnvironmentValue_Should_Map_Supported_LogLevels_Correctly(LogLevel logLevel, string expectedValue)
    {
        var result = logLevel.ToEnvironmentValue();

        await Assert.That(result).IsEqualTo(expectedValue);
        await Assert.That(LocalStack414LogLevels).Contains(result);
    }

    [Test]
    [Arguments(LogLevel.Critical)]
    [Arguments(LogLevel.None)]
    public async Task ToEnvironmentValue_Should_Reject_Unsupported_LogLevels(LogLevel unsupported)
    {
        var error = await Assert.That(() => unsupported.ToEnvironmentValue()).ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(error!.ParamName).IsEqualTo("level");
        await Assert.That(error.Message).Contains(unsupported.ToString());
    }

    [Test]
    [Arguments((LogLevel)999)]
    [Arguments((LogLevel)(-1))]
    public async Task ToEnvironmentValue_Should_Reject_Undefined_LogLevels(LogLevel invalidLogLevel)
    {
        var error = await Assert.That(() => invalidLogLevel.ToEnvironmentValue()).ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(error!.ParamName).IsEqualTo("level");
    }

    [Test]
    public async Task WithLogLevel_Emits_Only_Values_Accepted_By_LocalStack_4_14()
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        foreach (var level in new[] { LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error })
        {
            var localStack = builder.AddLocalStack($"ls-{level.ToString().ToLowerInvariant()}").WithLogLevel(level);
            var context = new EnvironmentCallbackContext(builder.ExecutionContext, localStack.Resource);
            foreach (var annotation in localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            {
                await annotation.Callback(context);
            }

            var value = (string)context.EnvironmentVariables["LS_LOG"];
            await Assert.That(LocalStack414LogLevels).Contains(value);
        }
    }
}
