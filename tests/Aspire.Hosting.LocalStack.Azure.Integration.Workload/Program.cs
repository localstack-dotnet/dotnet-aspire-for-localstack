using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aspire.Hosting.LocalStack.Azure.Integration.Workload;
using Azure.Storage.Blobs;

// Unchanged application workload: registers only Aspire's standard AddAzureBlobServiceClient("blobs")
// with no vendor-specific branches, custom transports, or TLS overrides.
var builder = Host.CreateApplicationBuilder(args);
builder.AddAzureBlobServiceClient("blobs");
OtherServices.AddClients(builder);

using var host = builder.Build();
await OtherServices.UseAsync(builder, host.Services).ConfigureAwait(false);

if (OtherServices.IsGiven(builder, "search"))
{
    return 0;
}

var client = host.Services.GetRequiredService<BlobServiceClient>();

var containerName = GetArg(args, "--container") ?? "az-probe";
var writeBlobName = GetArg(args, "--write-blob") ?? "host.bin";
var payloadSeed = GetArg(args, "--payload-seed") ?? "default-seed";
var crossReadBlobName = GetArg(args, "--cross-read-blob");

var payload = BuildDeterministicPayload(payloadSeed, length: 4102);
var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));

var container = client.GetBlobContainerClient(containerName);
await container.CreateIfNotExistsAsync().ConfigureAwait(false);

var blob = container.GetBlobClient(writeBlobName);
await blob.UploadAsync(new BinaryData(payload), overwrite: true).ConfigureAwait(false);

var downloaded = await blob.DownloadContentAsync().ConfigureAwait(false);
var downloadedHash = Convert.ToHexStringLower(SHA256.HashData(downloaded.Value.Content.ToArray()));

string? crossReadHash = null;
int? crossReadLength = null;

if (!string.IsNullOrWhiteSpace(crossReadBlobName))
{
    var peerBlob = container.GetBlobClient(crossReadBlobName);
    var peerContent = await peerBlob.DownloadContentAsync().ConfigureAwait(false);
    var peerBytes = peerContent.Value.Content.ToArray();
    crossReadLength = peerBytes.Length;
    crossReadHash = Convert.ToHexStringLower(SHA256.HashData(peerBytes));
}

var summary = new
{
    serviceUri = client.Uri.ToString(),
    accountName = client.AccountName,
    containerName,
    writeBlobName,
    writtenLength = payload.Length,
    expectedHash,
    downloadedHash,
    crossReadBlobName,
    crossReadLength,
    crossReadHash,
};

await Console.Out.WriteLineAsync(JsonSerializer.Serialize(summary)).ConfigureAwait(false);
return string.Equals(expectedHash, downloadedHash, StringComparison.Ordinal) ? 0 : 1;

static string? GetArg(string[] arguments, string name)
{
    for (var i = 0; i < arguments.Length - 1; i++)
    {
        if (string.Equals(arguments[i], name, StringComparison.Ordinal))
        {
            return arguments[i + 1];
        }
    }

    return null;
}

static byte[] BuildDeterministicPayload(string seed, int length)
{
    var result = new byte[length];
    var seedBytes = Encoding.UTF8.GetBytes(seed);
    for (var i = 0; i < length; i++)
    {
        result[i] = (byte)((seedBytes[i % seedBytes.Length] + (i * 31) + (i / 17)) & 0xFF);
    }

    return result;
}
