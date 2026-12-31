using Aspire.Hosting.Azure;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.Testing;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

/// <summary>Runs the sample in <c>playground/azure/functions</c>. Its functions host has a fixed port, so run one target framework at a time (<c>--framework</c>).</summary>
public sealed class FlociAzureFunctionsTests
{
    private const string Target = "https://example.com/ğüşİ?q=1";

    [Test]
    public async Task Link_Gets_Its_Qr_Image_And_Its_Analytics_Through_Queues_And_Tables()
    {
        using var timeout = HangGuard.After(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        await using var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.LocalStack_Functions_AppHost>(
            new DistributedApplicationTestingBuilderOptions { EnableDashboard = false }, [], ct);

        var floci = builder.Resources.OfType<FlociAzureResource>().Single();
        var functions = builder.CreateResourceBuilder(builder.Resources.OfType<AzureFunctionsProjectResource>().Single());
        FlociAzureWithAwsTests.KeepAwayFromRealClouds(functions).WithEnvironment("FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT", "1");
        FlociAzureWithAwsTests.KeepAwayFromRealClouds(builder.CreateResourceBuilder(builder.Resources.OfType<DotnetProjectResource>().Single()));

        await using var app = await builder.BuildAsync(ct);
        // The start waits for the page, and the page for the functions. Without the Azure Functions Core Tools they end at once, and only this wait notices it.
        var start = app.StartAsync(ct);
        await Task.WhenAny(start, app.ResourceNotifications.WaitForResourceHealthyAsync(functions.Resource.Name, WaitBehavior.StopOnResourceUnavailable, ct)).Unwrap();
        await start;
        await app.ResourceNotifications.WaitForResourceHealthyAsync("frontend", ct);
        using var page = app.CreateHttpClient("frontend", "http");
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        using var shortener = new HttpClient(handler) { BaseAddress = app.GetEndpoint(functions.Resource.Name, "http") };

        using var request = new StringContent(JsonSerializer.Serialize(new { Url = Target }), Encoding.UTF8, "application/json");
        using var created = await page.PostAsync(new Uri("/api/shorten", UriKind.Relative), request, ct);
        await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);
        using var link = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
        var slug = link.RootElement.GetProperty("id").GetString()!;

        using var redirect = await shortener.GetAsync(new Uri($"/{slug}", UriKind.Relative), ct);
        await Assert.That(redirect.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(redirect.Headers.Location).IsEqualTo(new Uri(Target));

        var snapshot = await WaitForSnapshotAsync(
            page,
            static snapshot => snapshot.Links is [{ QrStatus: "Ready", AccessCount: 1 }] && snapshot.AnalyticsEvents.Count is 2,
            "a finished QR image and two analytics events",
            ct);
        await Assert.That(snapshot.Links[0]).IsEqualTo(new Link(slug, Target, "Ready", 1));
        await Assert.That(snapshot.AnalyticsEvents).IsEquivalentTo([new AnalyticsEvent("url_created", slug, Target), new AnalyticsEvent("url_accessed", slug, Target)], CollectionOrdering.Any);

        // The app creates the tables. Aspire has no method that declares one, so nothing else shows them.
        await WaitForRowAsync(app, floci, "tables", "2 tables: ", ["/UrlAnalytics", "/Urls"], ct);
        await WaitForRowAsync(app, floci, "queues", " queues: ", ["/qr-jobs", "/url-analytics-events"], ct);
        await WaitForRowAsync(app, floci, "blobs", " container", ["/qr-codes"], ct);
        await WaitForRowAsync(app, floci, "resources", " resource", ["(Microsoft.Storage/storageAccounts)"], ct);

        // Aspire links each deployment to the real Azure portal.
        await Assert.That(app.ResourceNotifications.TryGetCurrentState("storage", out var storage)).IsTrue();
        await Assert.That(storage!.Snapshot.Urls).IsEmpty();

        using var image = await shortener.GetAsync(new Uri($"/{slug}/qr", UriKind.Relative), ct);
        await Assert.That(image.Content.Headers.ContentType?.MediaType).IsEqualTo("image/png");
        var picture = await image.Content.ReadAsByteArrayAsync(ct);
        await Assert.That(picture.AsSpan(1, 3).SequenceEqual("PNG"u8)).IsTrue();
    }

    private static Task<ResourceEvent> WaitForRowAsync(DistributedApplication app, FlociAzureResource floci, string service, string count, string[] names, CancellationToken ct) =>
        app.ResourceNotifications.WaitForResourceAsync($"{floci.Name}-{service}", row => !row.Snapshot.IsHidden
            && row.Snapshot.Properties.FirstOrDefault(static property => property.Name == CustomResourceKnownProperties.Source)?.Value is string shown
            && names.Prepend(count).All(expected => shown.Contains(expected, StringComparison.Ordinal)), ct);

    private static async Task<Snapshot> WaitForSnapshotAsync(HttpClient page, Func<Snapshot, bool> isExpected, string description, CancellationToken ct)
    {
        Snapshot? snapshot = null;
        await AzureDockerProcess.WaitUntilAsync(async token =>
        {
            using var response = await page.GetAsync(new Uri("/api/snapshot", UriKind.Relative), token);

            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            var answer = await response.Content.ReadAsStringAsync(token);
            snapshot = JsonSerializer.Deserialize<Snapshot>(answer, JsonSerializerOptions.Web);
            return snapshot is not null && isExpected(snapshot);
        }, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(2), description, ct);
        return snapshot!;
    }

    private sealed record Snapshot(IReadOnlyList<Link> Links, IReadOnlyList<AnalyticsEvent> AnalyticsEvents);

    private sealed record Link(string Slug, string Url, string QrStatus, int AccessCount);

    private sealed record AnalyticsEvent(string EventType, string Slug, string OriginalUrl);
}
