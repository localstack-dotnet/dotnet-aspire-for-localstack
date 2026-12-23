using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using LocalStack.Lambda.QrCodeGenerator;
using Microsoft.Azure.Functions.Worker;
using Net.Codecrete.QrCodeGenerator;

namespace LocalStack.Functions.UrlShortener;

/// <summary>The work in the background. A message in a queue starts each function.</summary>
public sealed class QueueFunctions(BlobServiceClient blobs, TableServiceClient tables)
{
    [Function("generate-qr")]
    public async Task GenerateQrAsync([QueueTrigger(StorageNames.QrJobs, Connection = "queues")] string slug, CancellationToken cancellationToken)
    {
        var links = tables.GetTableClient(StorageNames.Links);
        var link = await links.GetEntityAsync<TableEntity>(StorageNames.LinksPartition, slug, cancellationToken: cancellationToken).ConfigureAwait(false);

        var key = $"qr/{slug}.png";
        var image = QrCode.EncodeText(link.Value.GetString("Url"), QrCode.Ecc.Quartile).ToPng(scale: 10, border: 4);
        await blobs.GetBlobContainerClient(StorageNames.QrImages).GetBlobClient(key).UploadAsync(
            new BinaryData(image), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "image/png" } }, cancellationToken).ConfigureAwait(false);

        var ready = new TableEntity(StorageNames.LinksPartition, slug)
        {
            ["QrStatus"] = "Ready",
            ["QrObjectKey"] = key,
            ["QrGeneratedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        };
        await links.UpdateEntityAsync(ready, ETag.All, TableUpdateMode.Merge, cancellationToken).ConfigureAwait(false);
    }

    [Function("analyze")]
    public Task AnalyzeAsync([QueueTrigger(StorageNames.AnalyticsEvents, Connection = "queues")] AnalyticsEvent item, CancellationToken cancellationToken) =>
        tables.GetTableClient(StorageNames.Analytics).AddEntityAsync(
            new TableEntity(item.Slug, Guid.NewGuid().ToString())
            {
                ["EventType"] = item.EventType,
                ["OriginalUrl"] = item.Target,
                ["UserAgent"] = item.UserAgent,
                ["IpAddress"] = item.IpAddress,
            },
            cancellationToken);
}
