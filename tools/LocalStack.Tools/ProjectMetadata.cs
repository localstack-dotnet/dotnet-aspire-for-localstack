namespace LocalStack.Tools;

/// <summary>What the project of a package says about it.</summary>
internal sealed record ProjectMetadata(string PackageId, string VersionPrefix, string AspireVersion, string[] TargetFrameworks);
