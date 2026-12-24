using System.Text;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>
/// What a person or an agent can do with the resources of a row. The content of a message, an object or a result belongs to the
/// developer: it goes into the data of the answer. Aspire writes the message of a failed command into the log.
/// </summary>
internal static class EmulatorCommands
{
    private const int MaxMessages = 20;
    private const int MaxShownMessageLength = 2_000;
    private const int MaxShownResultLength = 10_000;

    /// <summary>The largest SQS message. Without a limit of ours, Aspire takes 8,000 characters.</summary>
    private const int MaxInputLength = 1_048_576;

    internal static void AddTo(IResourceBuilder<EmulatorServiceRow> row)
    {
        switch (row.Resource.Service.Key)
        {
            case "sqs":
                Add(row, "look-at-messages", "Look at messages", $"Shows up to {MaxMessages} messages of a queue. Looking does not take them.", "MailRead", [], LookAtMessagesAsync);
                Add(row, "send-message", "Send a message", "Sends a text to a queue.", "MailAdd", [Text("message", "Message", required: true)], SendMessageAsync);
                Add(row, "empty-queue", "Empty a queue", "Deletes all messages of a queue, after a question.", "Delete", [], EmptyQueueAsync, visibility: ResourceCommandVisibility.UI);
                break;
            case "s3":
                Add(row, "upload", "Upload", "Stores a file or a text in a bucket. A file can be chosen only in the dashboard; for a picture from the command line, use 'aws s3 cp'.", "ArrowUpload",
                    [new InteractionInput { Name = "file", Label = "File", InputType = InputType.File }, Text("text", "Or a text"), Text("name", "Name", placeholder: "The name of the file")], UploadAsync, ValidateUpload);
                break;
            case "lambda":
                Add(row, "invoke", "Invoke", "Runs a function that is in the emulator and shows its result. A Lambda project of the AppHost has its own test tool.", "Play",
                    [Text("payload", "Payload", placeholder: "{}")], InvokeAsync);
                break;
        }
    }

    /// <summary>These are on the row of the emulator, because a service that holds nothing has no row.</summary>
    internal static void AddTo<T>(IResourceBuilder<T> emulator) where T : ContainerResource, IAwsEmulatorBackend
    {
        if (!emulator.ApplicationBuilder.ExecutionContext.IsRunMode)
        {
            return;
        }

        EmulatorInventory.AddCommand(emulator, "Shows the AWS resources inside the emulator, by service.");
        AddCreate(emulator, "create-queue", "Create a queue", "Creates an SQS queue. A name that ends in .fifo makes a FIFO queue.", "MailInboxAdd", CreateQueueAsync);
        AddCreate(emulator, "create-bucket", "Create a bucket", "Creates an S3 bucket.", "FolderAdd", CreateBucketAsync);
    }

    private static void AddCreate<T>(IResourceBuilder<T> emulator, string name, string displayName, string description, string icon, Func<Call, Task<ExecuteCommandResult>> run)
        where T : ContainerResource, IAwsEmulatorBackend =>
        emulator.WithCommand(name, displayName, context => RunAsync(emulator.Resource, context, "name", run), new CommandOptions
        {
            Description = description,
            IconName = icon,
            Arguments = [Text("name", "Name", required: true, maxLength: 80)], // The longest name of a queue. A bucket has at most 63.
            UpdateState = EmulatorInventory.OnlyWhenHealthy,
        });

    private static InteractionInput Text(string name, string label, bool required = false, string? placeholder = null, int maxLength = MaxInputLength) =>
        new() { Name = name, Label = label, InputType = InputType.Text, Required = required, Placeholder = placeholder, MaxLength = maxLength };

    /// <summary>Adds a command whose first input is one of the resources of the row.</summary>
    private static void Add(IResourceBuilder<EmulatorServiceRow> row, string name, string displayName, string description, string icon, InteractionInput[] inputs, Func<Call, Task<ExecuteCommandResult>> run,
        Action<InputsDialogValidationContext>? validate = null, ResourceCommandVisibility visibility = ResourceCommandVisibility.UI | ResourceCommandVisibility.Api)
    {
        var (service, emulator) = (row.Resource.Service, (IAwsEmulatorBackend)row.Resource.Parent);
        row.WithCommand(name, displayName, context => RunAsync(emulator, context, service.Kind, run), new CommandOptions
        {
            Visibility = visibility,
            Description = $"{description} The command {EmulatorInventory.CommandName} of '{emulator.Name}' gives the names.",
            IconName = icon,
            IsHighlighted = true,
            Arguments =
            [
                // Aspire's own check of a choice does not say which values there are.
                new InteractionInput
                {
                    Name = service.Kind, Label = $"{char.ToUpperInvariant(service.Kind[0])}{service.Kind[1..]}", InputType = InputType.Choice, Required = true, AllowCustomChoice = true,
                    DynamicLoading = new InputLoadOptions { LoadCallback = context => LoadNamesAsync(service, emulator, context) },
                },
                .. inputs,
            ],
            ValidateArguments = context =>
            {
                var input = context.Inputs[service.Kind];
                if (input.Options is not { } options)
                {
                    context.AddValidationError(input, "The names could not be loaded. Close the dialog and try again.");
                }
                else if (!options.Any(option => option.Key == input.Value))
                {
                    context.AddValidationError(input, $"There is no {service.Kind} '{input.Value}'. There are: {Cut(string.Join(", ", options.Select(static option => option.Key)))}");
                }

                validate?.Invoke(context);
                return Task.CompletedTask;
            },
            UpdateState = EmulatorInventory.OnlyWhenHealthy,
        });
    }

    /// <param name="emulator">The emulator that gets the requests.</param>
    /// <param name="context">What Aspire gives to the command.</param>
    /// <param name="input">The input that names the queue, the bucket or the function.</param>
    /// <param name="run">The work of the command.</param>
    private static async Task<ExecuteCommandResult> RunAsync(IAwsEmulatorBackend emulator, ExecuteCommandContext context, string input, Func<Call, Task<ExecuteCommandResult>> run)
    {
        try
        {
            using var client = EmulatorRequest.Connect(emulator, context.Services.GetRequiredService<IHttpClientFactory>());
            client.Timeout = Timeout.InfiniteTimeSpan; // A function can run for minutes. The user can cancel.
            return await run(new Call(client, emulator, context.Arguments.GetString(input)!, context)).ConfigureAwait(false);
        }
        catch (Exception failure) when (!context.CancellationToken.IsCancellationRequested)
        {
            // A parser quotes a piece of the answer in its message.
            return CommandResults.Failure("The emulator did not answer as expected.", failure.Message);
        }
    }

    private static async Task LoadNamesAsync(EmulatorService service, IAwsEmulatorBackend emulator, LoadInputContext context)
    {
        var inventory = await EmulatorInventory.ReadAsync(emulator, context.Services.GetRequiredService<IHttpClientFactory>(), context.CancellationToken).ConfigureAwait(false);
        var found = inventory.FirstOrDefault(entry => entry.Service.Key == service.Key);
        if (found?.Failure is { } failure)
        {
            throw new InvalidOperationException($"{service.Title} could not be listed: {failure}");
        }

        context.Input.Options = [.. (found?.Items ?? []).Where(item => item.Kind == service.Kind).Select(static item => KeyValuePair.Create(item.Name, item.Name))];
    }

    private static async Task<ExecuteCommandResult> LookAtMessagesAsync(Call call)
    {
        var queueUrl = await GetQueueUrlAsync(call).ConfigureAwait(false);
        // Not ReceiveMessage: it counts as a receive, and can move a message to the dead-letter queue.
        var request = EmulatorRequest.Get(call.Emulator.Identity, "sqs", $"/_aws/sqs/messages?QueueUrl={Uri.EscapeDataString(queueUrl)}&ShowInvisible=true&ShowDelayed=true");
        return await AnswerAsync(call, request, (_, answer) =>
        {
            var messages = call.Emulator.ReadMessages(answer);
            var text = new StringBuilder().Append(call.Name).Append(" holds ").Append(messages.Length).Append(messages.Length == 1 ? " message." : " messages.")
                .AppendLine(messages.Length > MaxMessages ? $" These are the first {MaxMessages}." : string.Empty);
            foreach (var message in messages.Take(MaxMessages))
            {
                text.AppendLine().Append("--- ").AppendLine(message.Id).AppendLine(Cut(message.Body, MaxShownMessageLength));
            }

            return Show(text.ToString());
        }).ConfigureAwait(false);
    }

    private static async Task<ExecuteCommandResult> SendMessageAsync(Call call)
    {
        var body = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["QueueUrl"] = await GetQueueUrlAsync(call).ConfigureAwait(false),
            ["MessageBody"] = call.Arguments.GetString("message")!,
        };
        if (call.Name.EndsWith(".fifo", StringComparison.Ordinal))
        {
            body["MessageGroupId"] = "aspire-dashboard";
            body["MessageDeduplicationId"] = Guid.NewGuid().ToString();
        }

        return await AnswerAsync(call, Sqs(call, "SendMessage", body), static (_, answer) =>
        {
            using var sent = JsonDocument.Parse(answer);
            return Show($"Sent. The id of the message is {sent.RootElement.GetProperty("MessageId").GetString()}.");
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Aspire hides a command from the command line and from agents, but runs it for everybody who knows its name, and asks its own
    /// question only in the dashboard. So this asks itself, and does nothing when nobody can answer.
    /// </summary>
    private static async Task<ExecuteCommandResult> EmptyQueueAsync(Call call)
    {
        var person = call.Context.Services.GetRequiredService<IInteractionService>();
        if (!person.IsAvailable)
        {
            return CommandResults.Failure("A queue can be emptied only from the dashboard.");
        }

        var answer = await person.PromptConfirmationAsync("Empty a queue", $"Delete all messages of the queue '{call.Name}' in '{call.Emulator.Name}'? This cannot be undone.",
            new MessageBoxInteractionOptions { PrimaryButtonText = "Delete all messages" }, call.CancellationToken).ConfigureAwait(false);
        if (answer.Canceled || !answer.Data)
        {
            return CommandResults.Canceled();
        }

        var queueUrl = await GetQueueUrlAsync(call).ConfigureAwait(false);
        return await AnswerAsync(call, Sqs(call, "PurgeQueue", new { QueueUrl = queueUrl }), (_, _) => Show($"The queue '{call.Name}' is empty.")).ConfigureAwait(false);
    }

    private static Task<ExecuteCommandResult> CreateQueueAsync(Call call)
    {
        object body = call.Name.EndsWith(".fifo", StringComparison.Ordinal)
            ? new { QueueName = call.Name, Attributes = new { FifoQueue = "true" } }
            : new { QueueName = call.Name };
        return AnswerAsync(call, Sqs(call, "CreateQueue", body), (_, _) => Show($"The queue '{call.Name}' is ready."));
    }

    private static async Task<ExecuteCommandResult> CreateBucketAsync(Call call)
    {
        // AWS takes no location for us-east-1.
        var region = call.Emulator.Identity.Region;
        using var body = new StringContent(region is "us-east-1"
            ? string.Empty
            : $"<CreateBucketConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><LocationConstraint>{region}</LocationConstraint></CreateBucketConfiguration>");
        using var request = EmulatorRequest.Put(call.Emulator.Identity, "s3", $"/{Uri.EscapeDataString(call.Name)}", body);
        return await AnswerAsync(call, request, (_, _) => Show($"The bucket '{call.Name}' is ready.")).ConfigureAwait(false);
    }

    /// <summary>These checks run while the dialog is open, so that nobody has to choose the file again.</summary>
    private static void ValidateUpload(InputsDialogValidationContext context)
    {
        var (file, text, name) = (context.Inputs["file"], context.Inputs["text"], context.Inputs["name"]);
        var hasFile = file.GetFiles().Count > 0;
        if (!hasFile && !string.IsNullOrEmpty(file.Value))
        {
            context.AddValidationError(file, "A file can be chosen only in the dashboard. Give the content as text.");
        }
        else if (hasFile != string.IsNullOrEmpty(text.Value))
        {
            context.AddValidationError(text, "Give either a file or a text.");
        }

        if (!string.IsNullOrEmpty(text.Value) && !hasFile && string.IsNullOrEmpty(name.Value))
        {
            context.AddValidationError(name, "A text needs the name of the object.");
        }

        if (name.Value?.Split('/').Any(static part => part is "." or "..") == true)
        {
            context.AddValidationError(name, "A name cannot have '.' or '..' between slashes: the address would lead to another place.");
        }
    }

    private static async Task<ExecuteCommandResult> UploadAsync(Call call)
    {
        using var files = call.Arguments["file"].GetFiles();
        var name = call.Arguments.GetString("name");
        if (string.IsNullOrEmpty(name))
        {
            name = files[0].Name;
        }

        HttpContent content = files.Count > 0 ? new StreamContent(files[0].OpenRead()) : new StringContent(call.Arguments.GetString("text")!);
        var path = string.Join('/', name.Split('/').Select(Uri.EscapeDataString));
        using var request = EmulatorRequest.Put(call.Emulator.Identity, "s3", $"/{call.Name}/{path}", content);
        return await AnswerAsync(call, request, (_, _) => Show($"Stored as s3://{call.Name}/{name}")).ConfigureAwait(false);
    }

    private static Task<ExecuteCommandResult> InvokeAsync(Call call)
    {
        var payload = call.Arguments.GetString("payload") is { Length: > 0 } given ? given : "{}";
        var request = EmulatorRequest.Post(call.Emulator.Identity, "lambda", $"/2015-03-31/functions/{Uri.EscapeDataString(call.Name)}/invocations", payload, "application/json");
        return AnswerAsync(call, request, (response, result) =>
        {
            if (response.Headers.Contains("X-Amz-Function-Error"))
            {
                return CommandResults.Failure($"The function '{call.Name}' failed.", Cut(result));
            }

            return Show(result.Length == 0 ? "The function returned nothing." : Cut(result));
        });
    }

    private static async Task<string> GetQueueUrlAsync(Call call)
    {
        var request = Sqs(call, "GetQueueUrl", new { QueueName = call.Name });
        using var answer = JsonDocument.Parse(await EmulatorRequest.SendAsync(call.Client, request, call.CancellationToken).ConfigureAwait(false));
        return answer.RootElement.GetProperty("QueueUrl").GetString()!;
    }

    private static HttpRequestMessage Sqs(Call call, string operation, object body) =>
        EmulatorRequest.Post(call.Emulator.Identity, "sqs", "/", JsonSerializer.Serialize(body), "application/x-amz-json-1.0", $"AmazonSQS.{operation}");

    private static async Task<ExecuteCommandResult> AnswerAsync(Call call, HttpRequestMessage request, Func<HttpResponseMessage, string, ExecuteCommandResult> read)
    {
        using (request)
        {
            using var response = await call.Client.SendAsync(request, call.CancellationToken).ConfigureAwait(false);
            var answer = await response.Content.ReadAsStringAsync(call.CancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? read(response, answer) : CommandResults.Failure($"The emulator refused it with status {(int)response.StatusCode}.", Cut(answer));
        }
    }

    private static ExecuteCommandResult Show(string text) => CommandResults.Success(string.Empty, text, CommandResultFormat.Text, displayImmediately: true);

    private static string Cut(string text, int length = MaxShownResultLength) => text.Length <= length ? text : $"{text[..length]}\n(cut here: {length} of {text.Length} characters)";

    /// <summary>The client is connected to the emulator and has no time limit. The name is the chosen queue, bucket or function.</summary>
    private sealed record Call(HttpClient Client, IAwsEmulatorBackend Emulator, string Name, ExecuteCommandContext Context)
    {
        internal InteractionInputCollection Arguments => Context.Arguments;

        internal CancellationToken CancellationToken => Context.CancellationToken;
    }
}

internal sealed record QueueMessage(string Id, string Body);
