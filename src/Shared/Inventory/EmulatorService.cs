namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>A service of an emulator in the words of the dashboard.</summary>
/// <param name="Key">The name of the service in the name of its row.</param>
/// <param name="Title">The name that a person knows.</param>
/// <param name="Kind">What the service holds, in the singular.</param>
/// <param name="Icon">The FluentUI icon of the row.</param>
/// <param name="IsRegional">False when a listing returns the resources of every region.</param>
internal sealed record EmulatorService(string Key, string Title, string Kind, string Icon, bool IsRegional = true);
