namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>One resource inside the emulator. The address is its ARN or its URL.</summary>
internal sealed record InventoryItem(string Kind, string Name, string Address);
