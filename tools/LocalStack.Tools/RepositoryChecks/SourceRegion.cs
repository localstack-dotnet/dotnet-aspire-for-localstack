using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks;

/// <summary>A parsed part of a C# file and the number of file lines before it.</summary>
internal sealed record SourceRegion(CompilationUnitSyntax Root, int LineOffset);
