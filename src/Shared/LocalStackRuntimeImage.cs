namespace Aspire.Hosting.LocalStack.Shared;

internal sealed record LocalStackRuntimeImage(string Registry, string Image, string? Tag, string? Digest);
