using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>
/// What a command has of its own. <see cref="EmulatorCommands"/> adds the input for the name of the queue, the bucket or the function, and on a row
/// the sentence that says where to find the names.
/// </summary>
internal sealed record EmulatorCommand(string Name, string DisplayName, string Description, string Icon, Func<EmulatorCall, Task<ExecuteCommandResult>> Run)
{
    internal InteractionInput[] Inputs { get; init; } = [];

    /// <summary>
    /// Checks the inputs before the command runs. In the dashboard that is while the dialog is still open, so that nobody has to choose a file again.
    /// </summary>
    internal Action<InputsDialogValidationContext>? Validate { get; init; }

    internal ResourceCommandVisibility Visibility { get; init; } = ResourceCommandVisibility.UI | ResourceCommandVisibility.Api;
}
