using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public sealed class LocalStackHealthCheckTests : IDisposable
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TestHttpMessageHandler _messageHandler;
    private readonly HttpClient _httpClient;

    public LocalStackHealthCheckTests()
    {
        _messageHandler = new TestHttpMessageHandler();
        _httpClient = new HttpClient(_messageHandler);
        _httpClientFactory = Substitute.For<IHttpClientFactory>();
        _httpClientFactory.CreateClient(Constants.LocalStackHealthClientName).Returns(_httpClient);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _messageHandler.Dispose();
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Healthy_When_No_Services_Specified_And_Endpoint_Responds()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var emptyServices = ImmutableArray<string>.Empty;
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, emptyServices);

        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(result.Description).IsEqualTo("LocalStack is healthy");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Healthy_When_All_Services_Running()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs", "dynamodb");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupResponse(HttpStatusCode.OK, new
        {
            services = new
            {
                sqs = "running",
                dynamodb = "running",
            },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(result.Description).IsEqualTo("LocalStack is healthy.");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Service_Not_Running()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs", "dynamodb");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupResponse(HttpStatusCode.OK, new
        {
            services = new
            {
                sqs = "running",
                dynamodb = "starting",
            },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("dynamodb");
        await Assert.That(result.Description).Contains("not running");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Service_Missing()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs", "s3");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupResponse(HttpStatusCode.OK, new
        {
            services = new
            {
                sqs = "running",
                // s3 is missing
            },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("s3");
    }

    [Test]
    public async Task CheckHealthAsync_Handles_Case_Insensitive_Service_Names()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs", "dynamodb");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        // LocalStack returns uppercase service names
        _messageHandler.SetupResponse(HttpStatusCode.OK, new
        {
            services = new
            {
                SQS = "running",
                DynamoDB = "running",
            },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Healthy);
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Endpoint_Returns_Non_Success_Status()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupResponse(HttpStatusCode.ServiceUnavailable, new { });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).IsEqualTo("LocalStack is unhealthy.");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Services_Object_Missing()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupResponse(HttpStatusCode.OK, new { version = "1.0" }); // No services object

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("did not contain a 'services' object");
    }

    [Test]
    public async Task CheckHealthAsync_Handles_HttpRequestException()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupException(new HttpRequestException("Network error"));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("network error");
        await Assert.That(result.Exception).IsNotNull();
    }

    [Test]
    public async Task CheckHealthAsync_Handles_Timeout()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupException(new TaskCanceledException("Timeout", new TimeoutException("Operation timed out")));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("timed out");
        await Assert.That(result.Exception).IsNotNull();
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_IOException_Occurs()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupException(new IOException("Connection closed prematurely"));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("starting up");
        await Assert.That(result.Exception).IsTypeOf<IOException>();
    }

    [Test]
    public async Task CheckHealthAsync_Propagates_OperationCanceledException()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupException(new OperationCanceledException("Cancellation requested"));

        // This should NOT be caught by the generic handler anymore
        await Assert.That(async () => await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None))
            .ThrowsExactly<OperationCanceledException>();
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Ready_Stage_Not_Completed()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, []);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });
        _messageHandler.SetupInitResponse(HttpStatusCode.OK, new
        {
            completed = false,
            scripts = new[] { new { stage = "READY", name = "01-verify-email.sh", state = "RUNNING" } },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).IsEqualTo("LocalStack ready-stage init scripts are still running.");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_Naming_Failed_Script_When_Ready_Stage_Has_Error()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, []);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });
        _messageHandler.SetupInitResponse(HttpStatusCode.OK, new
        {
            completed = true,
            scripts = new[]
            {
                new { stage = "READY", name = "01-verify-email.sh", state = "SUCCESSFUL" },
                new { stage = "READY", name = "02-fail.sh", state = "ERROR" },
            },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).IsEqualTo("LocalStack ready-stage init script failed: 02-fail.sh.");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_Naming_Every_Unsuccessful_Script()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, []);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });
        _messageHandler.SetupInitResponse(HttpStatusCode.OK, new
        {
            completed = true,
            scripts = new[]
            {
                new { name = "02-fail.sh", state = "ERROR" },
                new { name = "03-skipped.sh", state = "UNKNOWN" },
            },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).IsEqualTo("LocalStack ready-stage init script failed: 02-fail.sh, 03-skipped.sh.");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Healthy_When_All_Ready_Stage_Scripts_Succeeded()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, []);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });
        _messageHandler.SetupInitResponse(HttpStatusCode.OK, new
        {
            completed = true,
            scripts = new[]
            {
                new { stage = "READY", name = "01-verify-email.sh", state = "SUCCESSFUL" },
                new { stage = "READY", name = "02-seed.sh", state = "SUCCESSFUL" },
            },
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(_messageHandler.RequestedPaths)
            .IsEquivalentTo(["/_localstack/health", "/_localstack/init/ready"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Healthy_When_Ready_Stage_Scripts_List_Is_Empty()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, []);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });
        _messageHandler.SetupInitResponse(HttpStatusCode.OK, new
        {
            completed = true,
            scripts = Array.Empty<object>(),
        });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(_messageHandler.RequestedPaths)
            .IsEquivalentTo(["/_localstack/health", "/_localstack/init/ready"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Ready_Init_Endpoint_Returns_NotFound()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, []);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });
        _messageHandler.SetupInitResponse(HttpStatusCode.NotFound, new { });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains(Constants.LocalStackReadyInitPath);
    }

    [Test]
    [Arguments("""{"scripts":[]}""")]
    [Arguments("""{"completed":true}""")]
    [Arguments("""{"completed":true,"scripts":[""")]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Ready_Init_Response_Is_Invalid(string json)
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, []);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { } });
        _messageHandler.SetupInitJson(HttpStatusCode.OK, json);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains(Constants.LocalStackReadyInitPath);
    }

    [Test]
    [Arguments("available")]
    [Arguments("disabled")]
    [Arguments("error")]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Service_Is_Not_Running_State(string state)
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { sqs = state } });

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("sqs");
    }

    [Test]
    public async Task CheckHealthAsync_Returns_Unhealthy_When_Health_Json_Is_Malformed()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var services = ImmutableArray.Create("sqs");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, services);

        _messageHandler.SetupRawHealthResponse(HttpStatusCode.OK, "{not-valid-json");

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("valid JSON");
    }

    [Test]
    public async Task CheckHealthAsync_Prefers_Eager_Service_Failure_Over_Ready_Init_Failure()
    {
        var healthCheckUri = new Uri("http://localhost:4566/_localstack/health");
        var healthCheck = new LocalStackHealthCheck(_httpClientFactory, healthCheckUri, ["dynamodb"]);
        _messageHandler.SetupResponse(HttpStatusCode.OK, new { services = new { dynamodb = "starting" } });
        _messageHandler.SetupInitJson(HttpStatusCode.OK, """{"completed":false,"scripts":[]}""");

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).IsEqualTo("LocalStack is unhealthy. The following required services are not running: dynamodb");
        await Assert.That(_messageHandler.RequestedPaths).IsEquivalentTo(["/_localstack/health"], CollectionOrdering.Matching);
    }

    /// <summary>
    /// Custom <see cref="HttpMessageHandler"/> for testing.
    /// </summary>
    private sealed class TestHttpMessageHandler : HttpMessageHandler
    {
        private (HttpStatusCode StatusCode, string Json) _healthResponse = (HttpStatusCode.InternalServerError, "{}");
        private (HttpStatusCode StatusCode, string Json) _initResponse = (HttpStatusCode.OK, """{"completed":true,"scripts":[]}""");
        private Exception? _exception;

        public List<string> RequestedPaths { get; } = [];

        public void SetupResponse(HttpStatusCode statusCode, object content)
        {
            _healthResponse = (statusCode, JsonSerializer.Serialize(content));
            _exception = null;
        }

        public void SetupRawHealthResponse(HttpStatusCode statusCode, string json)
        {
            _healthResponse = (statusCode, json);
            _exception = null;
        }

        public void SetupInitResponse(HttpStatusCode statusCode, object content) =>
            SetupInitJson(statusCode, JsonSerializer.Serialize(content));

        public void SetupInitJson(HttpStatusCode statusCode, string json)
        {
            _initResponse = (statusCode, json);
            _exception = null;
        }

        public void SetupException(Exception exception)
        {
            _exception = exception;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_exception is not null)
            {
                throw _exception;
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            RequestedPaths.Add(path);
            var (statusCode, json) = string.Equals(path, Constants.LocalStackReadyInitPath, StringComparison.Ordinal)
                ? _initResponse
                : _healthResponse;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
