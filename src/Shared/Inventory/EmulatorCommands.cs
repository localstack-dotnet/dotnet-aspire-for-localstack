using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>What a person or an agent can do with the resources of a row, in the same words for every cloud.</summary>
internal static class EmulatorCommands
{
    internal const int MaxMessages = 20;

    /// <summary>The largest SQS message. Without a limit of ours, Aspire takes 8,000 characters.</summary>
    private const int MaxInputLength = 1_048_576;

    internal static void AddQueueCommands(IResourceBuilder<EmulatorServiceRow> row, Func<EmulatorCall, Task<ExecuteCommandResult>> look,
        Func<EmulatorCall, Task<ExecuteCommandResult>> send, Func<EmulatorCall, Task<ExecuteCommandResult>> empty, params InteractionInput[] sendInputs)
    {
        Add(row, new EmulatorCommand("look-at-messages", "Look at messages", $"Shows up to {MaxMessages} messages of a queue. Looking does not take them.", "MailRead", look));
        Add(row, new EmulatorCommand("send-message", "Send a message", "Sends a text to a queue.", "MailAdd", send)
        {
            Inputs = [Text("message", "Message", required: true), .. sendInputs],
        });
        Add(row, new EmulatorCommand("empty-queue", "Empty a queue", "Deletes all messages of a queue, after a question.", "Delete", call => EmptyQueueAsync(call, empty))
        {
            Visibility = ResourceCommandVisibility.UI,
        });
    }

    /// <param name="row">The row that gets the command.</param>
    /// <param name="holder">What holds the file, with its article.</param>
    /// <param name="tool">The command line tool that stores a picture.</param>
    /// <param name="upload">Stores the content under the name.</param>
    internal static void AddUpload(IResourceBuilder<EmulatorServiceRow> row, string holder, string tool, Func<EmulatorCall, string, HttpContent, Task<ExecuteCommandResult>> upload)
    {
        var description = $"Stores a file or a text in {holder}. A file can be chosen only in the dashboard; for a picture from the command line, use '{tool}'.";
        Add(row, new EmulatorCommand("upload", "Upload", description, "ArrowUpload", call => UploadAsync(call, upload))
        {
            Inputs = [new InteractionInput { Name = "file", Label = "File", InputType = InputType.File }, Text("text", "Or a text"), Text("name", "Name", placeholder: "The name of the file")],
            Validate = ValidateUpload,
        });
    }

    /// <summary>A command on the row of the emulator, because a service that holds nothing has no row.</summary>
    internal static void AddCreate<T>(IResourceBuilder<T> emulator, EmulatorCommand command, int maxNameLength) where T : ContainerResource, ICloudEmulator =>
        emulator.WithCommand(command.Name, command.DisplayName, context => RunAsync(emulator.Resource, context, "name", command.Run), new CommandOptions
        {
            Description = command.Description,
            IconName = command.Icon,
            Arguments = [.. command.Inputs, Text("name", "Name", required: true, maxLength: maxNameLength)],
            ValidateArguments = CheckChoicesAsync,
            UpdateState = EmulatorInventory.OnlyWhenHealthy,
        });

    internal static InteractionInput Text(string name, string label, bool required = false, string? placeholder = null, int maxLength = MaxInputLength) =>
        new() { Name = name, Label = label, InputType = InputType.Text, Required = required, Placeholder = placeholder, MaxLength = maxLength };

    /// <summary>Adds a command whose first input is one of the resources of the row.</summary>
    internal static void Add(IResourceBuilder<EmulatorServiceRow> row, EmulatorCommand command)
    {
        var service = row.Resource.Service;
        var emulator = (ICloudEmulator)row.Resource.Parent;
        row.WithCommand(command.Name, command.DisplayName, context => RunAsync(emulator, context, service.Kind, command.Run), new CommandOptions
        {
            Visibility = command.Visibility,
            Description = $"{command.Description} The command {EmulatorInventory.CommandName} of '{emulator.Name}' gives the names.",
            IconName = command.Icon,
            IsHighlighted = true,
            Arguments = [Choice(emulator, service.Kind, service.Key, service.Kind), .. command.Inputs],
            ValidateArguments = context =>
            {
                command.Validate?.Invoke(context);
                return CheckChoicesAsync(context);
            },
            UpdateState = EmulatorInventory.OnlyWhenHealthy,
        });
    }

    /// <param name="emulator">The emulator that holds the choices.</param>
    /// <param name="name">The name of the input.</param>
    /// <param name="service">The key of the service that holds the choices.</param>
    /// <param name="kind">The kind of the choices.</param>
    internal static InteractionInput Choice(ICloudEmulator emulator, string name, string service, string kind) => new()
    {
        // Aspire's own check of a choice does not say which values there are.
        AllowCustomChoice = true,
        Name = name,
        Label = $"{char.ToUpperInvariant(name[0])}{name[1..]}",
        InputType = InputType.Choice,
        Required = true,
        DynamicLoading = new InputLoadOptions { LoadCallback = context => LoadNamesAsync(emulator, service, kind, context) },
    };

    private static Task CheckChoicesAsync(InputsDialogValidationContext context)
    {
        foreach (var input in context.Inputs.Where(static input => input.InputType is InputType.Choice))
        {
            if (input.Options is not { } options)
            {
                context.AddValidationError(input, "The names could not be loaded. Close the dialog and try again.");
            }
            else if (!options.Any(option => option.Key == input.Value))
            {
                context.AddValidationError(input, $"There is no {input.Name} '{input.Value}'. There are: {EmulatorAnswers.Cut(string.Join(", ", options.Select(static option => option.Key)))}");
            }
        }

        return Task.CompletedTask;
    }

    /// <param name="emulator">The emulator that gets the requests.</param>
    /// <param name="context">What Aspire gives to the command.</param>
    /// <param name="input">The input that names the queue, the bucket or the function.</param>
    /// <param name="run">The work of the command.</param>
    private static async Task<ExecuteCommandResult> RunAsync(ICloudEmulator emulator, ExecuteCommandContext context, string input, Func<EmulatorCall, Task<ExecuteCommandResult>> run)
    {
        try
        {
            using var client = await emulator.ConnectAsync(context.Services.GetRequiredService<IHttpClientFactory>(), context.CancellationToken).ConfigureAwait(false);
            client.Timeout = Timeout.InfiniteTimeSpan; // A function can run for minutes. The user can cancel.
            return await run(new EmulatorCall(client, emulator, context.Arguments.GetString(input)!, context)).ConfigureAwait(false);
        }
        catch (Exception failure) when (!context.CancellationToken.IsCancellationRequested)
        {
            // A parser quotes a piece of the answer in its message.
            return CommandResults.Failure("The emulator did not answer as expected.", failure.Message);
        }
    }

    private static async Task LoadNamesAsync(ICloudEmulator emulator, string service, string kind, LoadInputContext context)
    {
        var inventory = await EmulatorInventory.ReadAsync(emulator, context.Services.GetRequiredService<IHttpClientFactory>(), context.CancellationToken).ConfigureAwait(false);
        var found = inventory.FirstOrDefault(entry => entry.Service.Key == service);

        // Without a failure, or with only a part of the list, the user can go on with what there is. The row says what is missing.
        if (found is { Failure: { } failure, Items.IsEmpty: true })
        {
            throw new InvalidOperationException($"{found.Service.Title} could not be listed: {failure}");
        }

        context.Input.Options = [.. (found?.Items ?? []).Where(item => string.Equals(item.Kind, kind, StringComparison.OrdinalIgnoreCase)).Select(static item => KeyValuePair.Create(item.Name, item.Name))];
    }

    /// <summary>
    /// Aspire hides a command from the command line and from agents, but runs it for everybody who knows its name, and asks its own
    /// question only in the dashboard. So this asks itself, and does nothing when nobody can answer.
    /// </summary>
    private static async Task<ExecuteCommandResult> EmptyQueueAsync(EmulatorCall call, Func<EmulatorCall, Task<ExecuteCommandResult>> empty)
    {
        var person = call.Context.Services.GetRequiredService<IInteractionService>();
        if (!person.IsAvailable)
        {
            return CommandResults.Failure("A queue can be emptied only from the dashboard.");
        }

        var answer = await person.PromptConfirmationAsync("Empty a queue", $"Delete all messages of the queue '{call.Name}' in '{call.Emulator.Name}'? This cannot be undone.",
            new MessageBoxInteractionOptions { PrimaryButtonText = "Delete all messages" }, call.CancellationToken).ConfigureAwait(false);
        return answer.Canceled || !answer.Data ? CommandResults.Canceled() : await empty(call).ConfigureAwait(false);
    }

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

    private static async Task<ExecuteCommandResult> UploadAsync(EmulatorCall call, Func<EmulatorCall, string, HttpContent, Task<ExecuteCommandResult>> upload)
    {
        using var files = call.Arguments["file"].GetFiles();
        var name = call.Arguments.GetString("name");
        if (string.IsNullOrEmpty(name))
        {
            name = files[0].Name;
        }

        using HttpContent content = files.Count > 0 ? new StreamContent(files[0].OpenRead()) : new StringContent(call.Arguments.GetString("text")!);
        return await upload(call, name, content).ConfigureAwait(false);
    }

    /// <summary>The name in an address. A slash stays a slash.</summary>
    internal static string EscapePath(string name) => string.Join('/', name.Split('/').Select(Uri.EscapeDataString));

}
