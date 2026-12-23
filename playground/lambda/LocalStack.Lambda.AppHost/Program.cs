using Amazon;
using Aspire.Hosting.AWS.Lambda;
using LocalStack.Lambda.AppHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

var builder = DistributedApplication.CreateBuilder(args);

// Set up a configuration for the AWS .NET SDK.
var region = RegionEndpoint.GetBySystemName(builder.Configuration["Playground:Region"] ?? "us-west-2");
var awsConfig = builder.AddAWSSDKConfig().WithRegion(region);

// Outside us-east-1 the SQS and DynamoDB Streams event sources need Lambda test tool 0.17.0 or later, and Aspire.Hosting.AWS
// installs 0.14.1. This has to stand before the first Lambda function.
if (region != RegionEndpoint.USEast1)
{
    builder.AddAWSLambdaServiceEmulator(new LambdaEmulatorOptions { OverrideMinimumInstallVersion = "0.17.0" });
}

// The emulator's declaration is the only part that depends on the vendor. Playground:Emulator selects it.
switch (builder.Configuration["Playground:Emulator"]?.ToLowerInvariant())
{
    case null or "localstack":
        var localstack = builder
            .AddLocalStack("localstack")
            .WithReference(awsConfig)
            .WithEnvironment("DEBUG", "1")
            .WithLogLevel(LogLevel.Debug);
        if (builder.Configuration.GetValue<bool>("Playground:LocalStack:UseLegacy"))
        {
            localstack.WithLegacyRuntime();
        }

        break;
    case "floci":
        builder.AddFlociForAws("floci")
            .WithReference(awsConfig)
            .WithLogLevel(LogLevel.Debug);
        break;
    case var unknown:
        throw new InvalidOperationException($"Playground:Emulator is '{unknown}'. Use 'localstack' or 'floci'.");
}

var urlShortenerStack = builder
    .AddAWSCDKStack("custom", scope => new UrlShortenerStack(scope, "aspire-url-shortener"))
    .WithReference(awsConfig);

urlShortenerStack.AddOutput("QrBucketName", stack => stack.QrBucket.BucketName);
urlShortenerStack.AddOutput("UrlsTableName", stack => stack.UrlsTable.TableName);
urlShortenerStack.AddOutput("AnalyticsQueueUrl", stack => stack.AnalyticsQueue.QueueUrl);
urlShortenerStack.AddOutput("AnalyticsTableName", stack => stack.AnalyticsTable.TableName);

urlShortenerStack.WithTag("aws-repo", "integrations-on-dotnet-aspire-for-aws");

var urlShortenerLambda = builder
    .AddAWSLambdaFunction<Projects.LocalStack_Lambda_UrlShortener>(
        name: "UrlShortenerLambda",
        lambdaHandler: "LocalStack.Lambda.UrlShortener::LocalStack.Lambda.UrlShortener.Function::FunctionHandler")
    .WithReference(urlShortenerStack);

var redirectorLambda = builder
    .AddAWSLambdaFunction<Projects.LocalStack_Lambda_Redirector>(
        name: "RedirectorLambda",
        lambdaHandler: "LocalStack.Lambda.Redirector::LocalStack.Lambda.Redirector.Function::FunctionHandler")
    .WithReference(urlShortenerStack);

var qrStatusLambda = builder
    .AddAWSLambdaFunction<Projects.LocalStack_Lambda_Redirector>(
        name: "QrStatusLambda",
        lambdaHandler: "LocalStack.Lambda.Redirector::LocalStack.Lambda.Redirector.Function::FunctionHandler")
    .WithReference(urlShortenerStack);

builder.AddAWSLambdaFunction<Projects.LocalStack_Lambda_Analyzer>(
        name: "AnalyzerLambda",
        lambdaHandler: "LocalStack.Lambda.Analyzer::LocalStack.Lambda.Analyzer.Function::FunctionHandler")
    .WithSQSEventSource(urlShortenerStack.GetOutput("AnalyticsQueueUrl"))
    .WithReference(urlShortenerStack);

builder.AddAWSLambdaFunction<Projects.LocalStack_Lambda_QrCodeGenerator>(
        name: "QrCodeGeneratorLambda",
        lambdaHandler: "LocalStack.Lambda.QrCodeGenerator::LocalStack.Lambda.QrCodeGenerator.Function::FunctionHandler")
    .WithDynamoDBStreamsEventSource(urlShortenerStack.GetOutput("UrlsTableName"))
    .WithReference(urlShortenerStack);

var apiGateway = builder.AddAWSAPIGatewayEmulator("APIGatewayEmulator", APIGatewayType.HttpV2)
    .WithReference(urlShortenerLambda, Method.Post, "/shorten")
    .WithReference(redirectorLambda, Method.Get, "/{slug}")
    .WithReference(qrStatusLambda, Method.Get, "/{slug}/qr");

builder.AddDotnetProject("Frontend", "../LocalStack.Lambda.Frontend/LocalStack.Lambda.Frontend.csproj")
    .WithReference(urlShortenerStack)
    .WithEnvironment("ApiGateway__BaseUrl", apiGateway.GetEndpoint("http"))
    .WithExternalHttpEndpoints()
    .WaitFor(apiGateway);

await builder.Build().RunAsync().ConfigureAwait(false);
