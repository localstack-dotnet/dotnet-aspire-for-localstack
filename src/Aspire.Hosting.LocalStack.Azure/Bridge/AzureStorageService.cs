namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>One service of a storage account on the emulator, such as its queues.</summary>
/// <param name="Address">The address, without a slash at its end.</param>
/// <param name="Token">A token of the emulator for it.</param>
internal sealed record AzureStorageService(string Address, string Token);
