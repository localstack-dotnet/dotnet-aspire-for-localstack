// Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
// Originally copied from https://github.com/aws/integrations-on-dotnet-aspire-for-aws
// and adjusted for Aspire.Hosting.LocalStack. All rights reserved.

using Amazon;
using Aspire.Hosting.LocalStack.Container;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

// Set up a configuration for the AWS .NET SDK
var regionEndpoint = RegionEndpoint.USWest2;
var awsConfig = builder.AddAWSSDKConfig().WithProfile("default").WithRegion(regionEndpoint);

// Bootstrap the localstack container with enhanced configuration
var localstack = builder
    .AddLocalStack("localstack")
    .WithReference(awsConfig)
    .WithLifetime(ContainerLifetime.Session)
    .WithEnvironment("DEBUG", "1")
    .WithLogLevel(LocalStackLogLevel.Debug);
if (builder.Configuration.GetValue<bool>("Playground:LocalStack:UseLegacy"))
{
    localstack.WithLegacyRuntime();
}

// Provision application level resources like SQS queues and SNS topics defined in the CloudFormation template file app-resources.template.
var awsResources = builder.AddAWSCloudFormationTemplate("AspireSampleDevResources", "app-resources.template")
    .WithParameter("DefaultVisibilityTimeout", "30")
    // The LocalStack declaration above auto-wires this template.
    // Add the SDK configuration so the AppHost knows what account/region to provision the resources.
    .WithReference(awsConfig);

awsResources.WithTag("aws-repo", "integrations-on-dotnet-aspire-for-aws");

// The AWS SDK Config reference is inferred from the CloudFormation resource associated with the project. If the
// project doesn't have a CloudFormation resource, the AWS SDK Config reference can be assigned using the
// WithReference method.
builder.AddDotnetProject("Frontend", "../LocalStack.Provisioning.Frontend/LocalStack.Provisioning.Frontend.csproj")
    .WithExternalHttpEndpoints()
    // Demonstrating binding all the output variables to a section in IConfiguration. By default, they are bound to the AWS::Resources prefix.
    // The prefix is configurable by the optional configSection parameter.
    .WithReference(awsResources)
    // A project that reads template outputs receives the LocalStack.Client settings for the emulator.
    // Demonstrating binding a single output variable to an environment variable in the project.
    .WithEnvironment("ChatTopicArnEnv", awsResources.GetOutput("ChatTopicArn"))
    .WithEnvironment("ChatMessagesQueueUrlEnv", awsResources.GetOutput("ChatMessagesQueueUrl"));

await builder.Build().RunAsync().ConfigureAwait(false);
