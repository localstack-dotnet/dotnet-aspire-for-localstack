using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>A command as the dashboard, the command line and an agent see it.</summary>
/// <param name="Name">The name on the command line.</param>
/// <param name="DisplayName">The name in the dashboard.</param>
/// <param name="Description">What it does, for a person and for an agent.</param>
/// <param name="Icon">The icon in the dashboard.</param>
/// <param name="Run">The work of the command.</param>
internal sealed record EmulatorCommand(string Name, string DisplayName, string Description, string Icon, Func<EmulatorCall, Task<ExecuteCommandResult>> Run)
{
    internal InteractionInput[] Inputs { get; init; } = [];

    /// <summary>Checks the inputs while the dialog is open, so that nobody has to choose a file again.</summary>
    internal Action<InputsDialogValidationContext>? Validate { get; init; }

    internal ResourceCommandVisibility Visibility { get; init; } = ResourceCommandVisibility.UI | ResourceCommandVisibility.Api;
}

/// <summary>The client is connected to the emulator and has no time limit. The name is the chosen or the new queue, bucket or function.</summary>
internal sealed record EmulatorCall(HttpClient Client, ICloudEmulator Emulator, string Name, ExecuteCommandContext Context)
{
    internal InteractionInputCollection Arguments => Context.Arguments;

    internal CancellationToken CancellationToken => Context.CancellationToken;
}

internal sealed record QueueMessage(string Id, string Body);
