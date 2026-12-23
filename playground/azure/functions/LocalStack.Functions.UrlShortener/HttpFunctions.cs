using System.Globalization;
using System.Text.Json;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using LocalStack.Lambda.UrlShortener;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace LocalStack.Functions.UrlShortener;

/// <summary>The three addresses of the shortener, which an API gateway has in the Lambda sample, and one for the AppHost.</summary>
public sealed class HttpFunctions(BlobServiceClient blobs, QueueServiceClient queues, TableServiceClient tables)
{
    /// <summary>Answers as soon as the functions run. The page starts only then.</summary>
    [Function("health")]
    public static IActionResult Health([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "health")] HttpRequest _) => new OkResult();

    [Function("shorten")]
    public async Task<IActionResult> ShortenAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "shorten")] HttpRequest request)
    {
        var cancellationToken = request.HttpContext.RequestAborted;
        var url = (await request.ReadFromJsonAsync<ShortenRequest>(cancellationToken).ConfigureAwait(false))?.Url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            return new BadRequestObjectResult(new { error = "The 'url' property is missing or not a complete address" });
        }

        var slug = SlugGenerator.Create();
        var link = new TableEntity(StorageNames.LinksPartition, slug)
        {
            ["Url"] = url,
            ["CreatedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["QrStatus"] = "Pending",
        };
        await tables.GetTableClient(StorageNames.Links).AddEntityAsync(link, cancellationToken).ConfigureAwait(false);
        await queues.GetQueueClient(StorageNames.QrJobs).SendMessageAsync(slug, cancellationToken).ConfigureAwait(false);
        await SendAnalyticsAsync("url_created", slug, url, request, cancellationToken).ConfigureAwait(false);

        return new CreatedResult((string?)null, new ShortenResponse(slug, "Pending", $"/{slug}/qr"));
    }

    [Function("redirect")]
    public async Task<IActionResult> RedirectAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "{slug}")] HttpRequest request, string slug)
    {
        var cancellationToken = request.HttpContext.RequestAborted;
        var link = await tables.GetTableClient(StorageNames.Links)
            .GetEntityIfExistsAsync<TableEntity>(StorageNames.LinksPartition, slug, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!link.HasValue)
        {
            return new NotFoundResult();
        }

        var url = link.Value!.GetString("Url");
        await SendAnalyticsAsync("url_accessed", slug, url, request, cancellationToken).ConfigureAwait(false);
        return new RedirectResult(new Uri(url).AbsoluteUri); // Escaped, because a header takes only ASCII.
    }

    [Function("qr")]
    public async Task<IActionResult> QrAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "{slug}/qr")] HttpRequest request, string slug)
    {
        var cancellationToken = request.HttpContext.RequestAborted;
        var link = await tables.GetTableClient(StorageNames.Links)
            .GetEntityIfExistsAsync<TableEntity>(StorageNames.LinksPartition, slug, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!link.HasValue)
        {
            return new NotFoundResult();
        }

        if (link.Value!.GetString("QrObjectKey") is not { } key)
        {
            return new AcceptedResult((string?)null, new { slug, qrStatus = "Pending" });
        }

        var image = blobs.GetBlobContainerClient(StorageNames.QrImages).GetBlobClient(key);
        return new FileStreamResult(await image.OpenReadAsync(cancellationToken: cancellationToken).ConfigureAwait(false), "image/png");
    }

    private async Task SendAnalyticsAsync(string eventType, string slug, string url, HttpRequest request, CancellationToken cancellationToken)
    {
        var userAgent = request.Headers.UserAgent.ToString();
        var ipAddress = request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var message = JsonSerializer.Serialize(new AnalyticsEvent(eventType, slug, url, userAgent, ipAddress));
        await queues.GetQueueClient(StorageNames.AnalyticsEvents).SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private sealed record ShortenRequest(string Url);

    private sealed record ShortenResponse(string Id, string QrStatus, string QrPath);
}
