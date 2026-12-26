namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>The variables of a program on this machine and of a container beside the same emulator.</summary>
internal sealed record BothSettings(IReadOnlyDictionary<string, string> Host, IReadOnlyDictionary<string, string> Contained);
