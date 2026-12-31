using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LocalStack.Tools.RepositoryChecks.Snippets;

/// <summary>
/// Compiles each example as the body of a method, against the packages as the repository builds them now. An example
/// may use the names below without declaring them, and the types that another example of its page declares.
/// </summary>
internal sealed class SnippetCompiler(IReadOnlyList<MetadataReference> references)
{
    private const string ReferenceProject = "tools/LocalStack.Snippets/LocalStack.Snippets.csproj";

    private const string Imports = """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using Amazon;
        using Amazon.DynamoDBv2;
        using Amazon.S3;
        using Amazon.SimpleNotificationService;
        using Aspire.Hosting;
        using Aspire.Hosting.ApplicationModel;
        using Aspire.Hosting.AWS;
        using Aspire.Hosting.LocalStack;
        using LocalStack.Client.Extensions;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Logging;

        """;

    private const string Ambient = """
        static string[] args = [];
        static IDistributedApplicationBuilder builder = null!;
        static DistributedApplication app = null!;
        static IAWSSDKConfig awsConfig = null!;
        static IResourceBuilder<LocalStackResource> localStack = null!;
        static IResourceBuilder<FlociAwsResource> floci = null!;
        static IResourceBuilder<ParameterResource> activation = null!;

        """;

    private const string AmbientTypes = """
        namespace Projects
        {
            public sealed class Api : Aspire.Hosting.IProjectMetadata { public string ProjectPath => ""; }
            public sealed class Reports : Aspire.Hosting.IProjectMetadata { public string ProjectPath => ""; }
        }

        internal sealed class AppStack(Constructs.Construct scope, string id) : Amazon.CDK.Stack(scope, id);
        """;

    /// <summary>C# 14 is the language of an AppHost on the oldest supported framework.</summary>
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp14);

    private static readonly CSharpCompilationOptions CompilationOptions = new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);

    /// <summary>Builds the packages and takes the references of the project that lists what an example may use.</summary>
    internal static async Task<SnippetCompiler> CreateAsync(string root, CancellationToken cancellationToken)
    {
        var info = ProcessRunner.Create("dotnet", root,
            ["build", ReferenceProject, "--configuration", ToolApp.Configuration, "-target:ResolveReferences", "-getItem:ReferencePath"]);
        var result = await ProcessRunner.RunAsync(info, null, null, echo: false, cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"{ReferenceProject}: the packages do not build.{Environment.NewLine}{result.Output}");
        }

        var paths = JsonNode.Parse(result.Output)?["Items"]?["ReferencePath"]?.AsArray().Select(static item => item!["Identity"]!.GetValue<string>());
        return new SnippetCompiler([.. (paths ?? []).Select(static path => MetadataReference.CreateFromFile(path))]);
    }

    internal IEnumerable<Finding> Find(IReadOnlyList<Snippet> page)
    {
        var units = page.Select(static snippet => (Snippet: snippet, Unit: SyntaxFactory.ParseCompilationUnit(snippet.Code, options: ParseOptions))).ToArray();
        var types = units.Where(static unit => unit.Unit.Members.Count > 0 && unit.Unit.Members.All(static member => member is not GlobalStatementSyntax))
            .ToDictionary(static unit => unit.Snippet, static unit => Tree(unit.Snippet, Imports, unit.Snippet.Code, string.Empty));
        var ambient = CSharpSyntaxTree.ParseText(AmbientTypes, ParseOptions);
        return units.SelectMany(unit => Compile(types.ContainsKey(unit.Snippet)
                ? [ambient, .. types.Values]
                : [ambient, .. types.Values, MethodBody(unit.Snippet, unit.Unit)]))
            .Distinct();
    }

    private IEnumerable<Finding> Compile(IReadOnlyList<SyntaxTree> trees) =>
        CSharpCompilation.Create("Snippet", trees, references, CompilationOptions).GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(static error => (Error: error, Span: error.Location.GetMappedLineSpan()))
            .Select(static error => new Finding(error.Span.Path, error.Span.StartLinePosition.Line + 1,
                $"Snippets: {error.Error.Id}: {error.Error.GetMessage(CultureInfo.InvariantCulture)} Correct the example, or name what it may use in SnippetCompiler."));

    /// <summary>The statements in a method, with their <c>using</c> directives moved to the top of the file.</summary>
    private static SyntaxTree MethodBody(Snippet snippet, CompilationUnitSyntax unit)
    {
        var body = snippet.Code.ToCharArray();
        foreach (var directive in unit.Usings)
        {
            for (var index = directive.SpanStart; index < directive.Span.End; index++)
            {
                body[index] = body[index] == '\n' ? '\n' : ' ';
            }
        }

        var usings = string.Concat(unit.Usings.Select(directive =>
            Line(snippet, directive.GetLocation().GetLineSpan().StartLinePosition.Line) + directive.WithoutTrivia().ToString() + "\n"));
        return Tree(snippet, $"{Imports}{usings}#line default\nstatic class Example {{\n{Ambient}static async Task RunAsync() {{\n", new string(body), "\n} }");
    }

    private static SyntaxTree Tree(Snippet snippet, string before, string code, string after) =>
        CSharpSyntaxTree.ParseText($"{before}{Line(snippet, 0)}{code}{after}", ParseOptions);

    private static string Line(Snippet snippet, int offset) => string.Create(CultureInfo.InvariantCulture, $"#line {snippet.Line + offset} \"{snippet.Page}\"\n");
}
