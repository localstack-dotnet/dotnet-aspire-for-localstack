using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Unicode;
using System.Xml.Linq;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>What the commands of the Azure rows ask a storage account of the emulator.</summary>
internal static class AzureCommands
{
    /// <summary>The longest name of a queue and of a container.</summary>
    private const int MaxNameLength = 63;

    internal static void AddTo(IResourceBuilder<EmulatorServiceRow> row)
    {
        switch (row.Resource.Service.Key)
        {
            case "queues":
                // No form is right for everybody: Functions moves a message that is not Base64 to the poison queue, and a client of the SDK does not decode by itself.
                var base64 = new InteractionInput { Name = "base64", Label = "Encode as Base64", InputType = InputType.Boolean, Value = "true", Description = "Azure Functions needs it. Turn it off for an app that reads plain text." };
                EmulatorCommands.AddQueueCommands(row, LookAtMessagesAsync, SendMessageAsync, ClearQueueAsync, base64);
                break;
            case "blobs":
                EmulatorCommands.AddUpload(row, "a container", "az storage blob upload", UploadAsync);
                break;
        }
    }

    internal static void AddTo<T>(IResourceBuilder<T> emulator) where T : ContainerResource, IAzureEmulatorBackend
    {
        EmulatorInventory.AddCommand(emulator, "Shows the Azure resources inside the emulator, by service.");
        AddCreate("create-queue", "Create a queue", "Creates a queue in a storage account.", "MailInboxAdd", CreateQueueAsync);
        AddCreate("create-container", "Create a container", "Creates a blob container in a storage account.", "FolderAdd", CreateContainerAsync);

        void AddCreate(string name, string displayName, string description, string icon, Func<EmulatorCall, Task<ExecuteCommandResult>> run) =>
            EmulatorCommands.AddCreate(emulator, name, displayName, description, icon, MaxNameLength, run, EmulatorCommands.Choice(emulator.Resource, "account", AzureInventory.Resources.Key, AzureInventory.StorageAccount));
    }

    private static async Task<ExecuteCommandResult> LookAtMessagesAsync(EmulatorCall call)
    {
        var count = 0;
        var counted = await AskAsync(call, HttpMethod.Get, "queue", call.Name, "?comp=metadata", (response, _) =>
        {
            count = int.Parse(response.Headers.GetValues("x-ms-approximate-messages-count").Single(), CultureInfo.InvariantCulture);
            return CommandResults.Success();
        }).ConfigureAwait(false);
        return counted.Success
            ? await AskAsync(call, HttpMethod.Get, "queue", call.Name, $"/messages?peekonly=true&numofmessages={EmulatorCommands.MaxMessages}", (_, answer) =>
                EmulatorCommands.ShowMessages(call.Name, count, [.. XDocument.Parse(answer).Descendants("QueueMessage").Select(Read)])).ConfigureAwait(false)
            : counted;
    }

    private static QueueMessage Read(XElement message)
    {
        var (id, body) = (message.Element("MessageId")!.Value, message.Element("MessageText")!.Value);
        var bytes = new byte[body.Length];
        return Convert.TryFromBase64String(body, bytes, out var length) && length > 0 && Utf8.IsValid(bytes.AsSpan(0, length))
            ? new QueueMessage($"{id}, decoded from Base64", Encoding.UTF8.GetString(bytes, 0, length))
            : new QueueMessage(id, body);
    }

    private static Task<ExecuteCommandResult> SendMessageAsync(EmulatorCall call)
    {
        var text = call.Arguments.GetString("message")!;
        var body = new XElement("QueueMessage", new XElement("MessageText", call.Arguments.GetBoolean("base64") ? Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) : text));
        return AskAsync(call, HttpMethod.Post, "queue", call.Name, "/messages",
            static (_, answer) => EmulatorCommands.ShowSent(XDocument.Parse(answer).Descendants("MessageId").Single().Value), new StringContent(body.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/xml"));
    }

    private static Task<ExecuteCommandResult> ClearQueueAsync(EmulatorCall call) =>
        AskAsync(call, HttpMethod.Delete, "queue", call.Name, "/messages", (_, _) => EmulatorCommands.Show($"The queue '{call.Name}' is empty."));

    private static Task<ExecuteCommandResult> CreateQueueAsync(EmulatorCall call) =>
        AskAsync(call, HttpMethod.Put, "queue", $"{call.Arguments.GetString("account")}/{call.Name}", string.Empty, (_, _) => EmulatorCommands.Show($"The queue '{call.Name}' is ready."));

    private static Task<ExecuteCommandResult> CreateContainerAsync(EmulatorCall call) =>
        AskAsync(call, HttpMethod.Put, "blob", $"{call.Arguments.GetString("account")}/{call.Name}", "?restype=container", (_, _) => EmulatorCommands.Show($"The container '{call.Name}' is ready."));

    private static Task<ExecuteCommandResult> UploadAsync(EmulatorCall call, string name, HttpContent content)
    {
        content.Headers.Add("x-ms-blob-type", "BlockBlob");
        return AskAsync(call, HttpMethod.Put, "blob", call.Name, $"/{EmulatorCommands.EscapePath(name)}", (_, _) => EmulatorCommands.Show($"Stored as {call.Name}/{name}"), content);
    }

    /// <param name="call">The command.</param>
    /// <param name="method">The method of the request.</param>
    /// <param name="service">The name of the service in the addresses of an account.</param>
    /// <param name="resource">The storage account, a slash, and the name of the queue or the container, as in the rows.</param>
    /// <param name="rest">What follows the name in the address.</param>
    /// <param name="read">Reads the answer.</param>
    /// <param name="content">What is sent.</param>
    private static async Task<ExecuteCommandResult> AskAsync(EmulatorCall call, HttpMethod method, string service, string resource, string rest, Func<HttpResponseMessage, string, ExecuteCommandResult> read, HttpContent? content = null)
    {
        var slash = resource.IndexOf('/', StringComparison.Ordinal);
        var (address, token) = await AzureInventory.FindServiceAsync(call.Client, (IAzureEmulatorBackend)call.Emulator, resource[..slash], service, call.CancellationToken).ConfigureAwait(false);
        // Floci takes a name that Azure refuses. An address that ends early at a '#' would name another queue, and a DELETE on that deletes it.
        var request = new HttpRequestMessage(method, $"{address}/{Uri.EscapeDataString(resource[(slash + 1)..])}{rest}") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("x-ms-version", AdoptedStorageChildHealthCheck.StorageApiVersion);
        return await EmulatorCommands.AnswerAsync(call, request, read).ConfigureAwait(false);
    }
}
