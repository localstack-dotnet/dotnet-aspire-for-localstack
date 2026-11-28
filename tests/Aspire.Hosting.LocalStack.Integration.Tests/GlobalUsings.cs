global using System.Globalization;
global using System.Net;
#if !NET11_0_OR_GREATER
global using System.Net.Http.Json;
#endif
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using Amazon;
global using Amazon.DynamoDBv2;
global using Amazon.S3;
global using Amazon.S3.Util;
global using Amazon.SimpleNotificationService;
global using Amazon.SQS;
global using Amazon.SQS.Model;
global using Aspire.Hosting.ApplicationModel;
global using Aspire.Hosting.AWS.CloudFormation;
global using Aspire.Hosting.LocalStack.Container;
global using Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;
global using Aspire.Hosting.Testing;
global using LocalStack.Client;
global using LocalStack.Client.Contracts;
global using LocalStack.Client.Enums;
global using LocalStack.Client.Options;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Logging;
global using TUnit.Core.Interfaces;
