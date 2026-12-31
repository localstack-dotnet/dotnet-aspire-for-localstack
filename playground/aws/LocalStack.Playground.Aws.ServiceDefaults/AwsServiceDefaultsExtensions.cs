using AWS.Messaging.Telemetry.OpenTelemetry;
using LocalStack.Playground.Aws.ServiceDefaults.ActivitySources;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Instrumentation.AWSLambda;
using OpenTelemetry.Trace;

namespace LocalStack.Playground.Aws.ServiceDefaults;

public static class AwsServiceDefaultsExtensions
{
    /// <summary>Adds the service defaults of all examples, and the traces of the AWS SDK, Lambda and AWS.Messaging.</summary>
    public static TBuilder AddAwsServiceDefaults<TBuilder>(this TBuilder builder, Action<LocalStackPlaygroundServiceDefaultsOptions>? configure = null)
        where TBuilder : IHostApplicationBuilder =>
        builder.AddServiceDefaults(options =>
        {
            configure?.Invoke(options);
            options.ConfigureTracingAfterDefaults(static tracing => tracing
                .AddAWSInstrumentation()
                .AddAWSLambdaConfigurations(static lambda => lambda.DisableAwsXRayContextExtraction = true)
                .AddAWSMessagingInstrumentation()
                .AddSource(UrlShortenerActivitySource.ActivitySourceName)
                .AddSource(QrCodeGeneratorActivitySource.ActivitySourceName)
                .AddSource(RedirectorActivitySource.ActivitySourceName));
        });
}
