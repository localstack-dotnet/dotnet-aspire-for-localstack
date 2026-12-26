using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Checks the outputs of a deployment before they become the connection settings of an app. An address that it finds passes only when it ends at
/// the emulator, and the public names of Azure that an emulator gives out are translated. Any other one ends the deployment. It finds an address
/// by the name of the output or by a part that it knows, so a bare host name of some services passes.
/// </summary>
/// <param name="emulatorAddress">The address of the emulator, where the deployment went.</param>
/// <param name="emulatorName">The name for messages.</param>
/// <param name="translateStorageEndpoint">Translates the address of a storage service, for the account of the deployment.</param>
/// <param name="translateServiceAddress">Translates the address of another service, or gives null for one that the emulator does not have.</param>
internal sealed class AzureDeploymentOutputs(
    Uri emulatorAddress,
    string emulatorName,
    Func<string, string, Uri> translateStorageEndpoint,
    Func<Uri, string?, Uri?> translateServiceAddress)
{
    private static readonly string[] StorageOutputKeys =
    [
        "blobEndpoint",
        "queueEndpoint",
        "tableEndpoint",
        "dataLakeEndpoint",
    ];

    private static readonly string[] EndpointOutputKeySuffixes =
    [
        "Endpoint",
        "Uri",
        "Url",
    ];

    private static readonly string[] RecognizedAzureHostHints =
    [
        ".windows.net",
        ".azure.com",
        ".azure.net",
        ".localstack.cloud",
    ];

    /// <summary>The deployment with translated addresses, or null when nothing in it changes.</summary>
    internal string? Translate(string deployment)
    {
        var root = Parse(deployment);

        if (root?["properties"] is not JsonObject properties
            || !string.Equals(properties["provisioningState"]?.GetValue<string>(), "Succeeded", StringComparison.OrdinalIgnoreCase)
            || properties["outputs"] is not JsonObject outputs)
        {
            return null;
        }

        var account = outputs["name"] is JsonObject name && name["value"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var addresses = outputs.SelectMany(static output => FindAddresses(output.Key, (output.Value as JsonObject)?["value"])).ToArray();
        var changed = false;

        foreach (var address in addresses)
        {
            var translated = ValidateAndTranslateOutput(address.Key, address.Text, account);

            if (!string.Equals(address.Text, translated, StringComparison.Ordinal))
            {
                address.Node.ReplaceWith(translated);
                changed = true;
            }
        }

        return changed ? root.ToJsonString() : null;
    }

    private static JsonObject? Parse(string deployment)
    {
        if (string.IsNullOrWhiteSpace(deployment))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(deployment) as JsonObject;
        }
        catch (JsonException)
        {
            return null; // The Azure client reads the same body, fails on it, and Aspire publishes no output.
        }
    }

    /// <summary>Every text in an output that has to be checked, also inside objects and lists.</summary>
    private static IEnumerable<OutputAddress> FindAddresses(string key, JsonNode? node) => node switch
    {
        JsonObject properties => properties.SelectMany(static property => FindAddresses(property.Key, property.Value)),
        JsonArray items => items.SelectMany(item => FindAddresses(key, item)),
        JsonValue value when value.TryGetValue<string>(out var text)
            && (IsEndpointOrUriOutput(key, text) || AzureIdentitySentinel.IsStorageAccountWithoutEndpoint(text)) => [new OutputAddress(key, value, text)],
        _ => [],
    };

    /// <summary>The output is an address or a connection string, such as <c>Endpoint=https://…;Key=…</c>. Each address in it has to pass.</summary>
    private string ValidateAndTranslateOutput(string outputKey, string rawValue, string? expectedAccountName)
    {
        if (AzureIdentitySentinel.IsStorageAccountWithoutEndpoint(rawValue))
        {
            throw new AzureDeploymentRejectedException(
                $"{emulatorName} rejected ARM output '{outputKey}' because it names a storage account without an endpoint. " +
                "A client would go to public Azure. Put the endpoint of every storage service that the app uses into the output, " +
                "for example BlobEndpoint and QueueEndpoint, and add an output 'name' with the name of the account.");
        }

        if (!IsEndpointOrUriOutput(outputKey: string.Empty, rawValue))
        {
            return ValidateAndTranslateUriOutput(outputKey, rawValue, expectedAccountName);
        }

        return string.Join(';', rawValue.Split(';').Select(part =>
        {
            var start = part.AsSpan(0, Math.Max(part.IndexOf("://", StringComparison.Ordinal), 0)).LastIndexOf('=') + 1;
            return IsEndpointOrUriOutput(outputKey: string.Empty, part)
                ? part[..start] + ValidateAndTranslateUriOutput(outputKey, part[start..], expectedAccountName)
                : part;
        }));
    }

    private string ValidateAndTranslateUriOutput(string outputKey, string rawValue, string? expectedAccountName)
    {
        if (!AzureEndpointTranslator.TryParseHttpAddress(rawValue, out var uri))
        {
            throw new AzureDeploymentRejectedException(
                $"{emulatorName} rejected invalid ARM output URI for '{outputKey}'.");
        }

        if (AzureEndpointTranslator.HasUserInfoQueryOrFragment(uri))
        {
            throw new AzureDeploymentRejectedException(
                $"{emulatorName} rejected ARM output URI for '{outputKey}' containing userinfo, query, or fragment.");
        }

        // In a list such as "https://a/,https://b/", everything after the first address reads as its path.
        if (IsEndpointOrUriOutput(outputKey: string.Empty, uri.AbsolutePath))
        {
            throw new AzureDeploymentRejectedException($"{emulatorName} rejected ARM output '{outputKey}' because another address follows the first one.");
        }

        if (IsStorageEndpointOutput(outputKey, uri.Host))
        {
            if (string.IsNullOrWhiteSpace(expectedAccountName) || !AzureEndpointTranslator.IsValidStorageAccountName(expectedAccountName))
            {
                throw new AzureDeploymentRejectedException(
                    $"{emulatorName} rejected storage output '{outputKey}' because the deployment did not provide a valid storage account name.");
            }

            return translateStorageEndpoint(rawValue, expectedAccountName).AbsoluteUri;
        }

        // The address of the emulator itself, or a name under it, such as a vault of LocalStack, on the port of this emulator.
        if (ArmTargetGuard.IsAllowedLocalArmUri(uri)
            && $".{uri.Host}".EndsWith($".{emulatorAddress.Host}", StringComparison.OrdinalIgnoreCase)
            && uri.Port == emulatorAddress.Port)
        {
            return uri.AbsoluteUri;
        }

        return translateServiceAddress(uri, expectedAccountName)?.AbsoluteUri
            ?? throw new AzureDeploymentRejectedException(
                $"{emulatorName} rejected unrecognized public or non-local host '{uri.Host}' on ARM output '{outputKey}'.");
    }

    private static bool IsEndpointOrUriOutput(string outputKey, string value)
    {
        if (EndpointOutputKeySuffixes.Any(suffix => outputKey.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (value.Contains("://", StringComparison.Ordinal))
        {
            return true;
        }

        return RecognizedAzureHostHints.Any(hint => value.Contains(hint, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsStorageEndpointOutput(string outputKey, string host)
    {
        if (StorageOutputKeys.Any(key => string.Equals(key, outputKey, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return host.Contains(".blob.", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".queue.", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".table.", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".dfs.", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record OutputAddress(string Key, JsonValue Node, string Text);
}
