using PublicApiGenerator;

namespace Aspire.Hosting.LocalStack.Unit.Tests.TestUtilities;

/// <summary>Compares the public API of a package with the reviewed baseline next to the test assembly.</summary>
internal static class PublicApiBaseline
{
    private const string ApprovedFile = "PublicApi.approved.txt";

    internal static async Task AssertUnchangedAsync(Type packageType)
    {
        var assembly = packageType.Assembly;
        var options = new ApiGeneratorOptions
        {
            IncludeAssemblyAttributes = false,
            // The generator leaves out System and Microsoft namespaces by default; a public type there ships like any other.
            DenyNamespacePrefixes = [],
        };
        var actual = assembly.GeneratePublicApi(options).ReplaceLineEndings("\n") + "\n";
        var approvedFile = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, ApprovedFile));
        var approved = approvedFile.ReplaceLineEndings("\n");

        if (string.Equals(approved, actual, StringComparison.Ordinal))
        {
            return;
        }

        var received = Path.Combine(AppContext.BaseDirectory, "PublicApi.received.txt");
        await File.WriteAllTextAsync(received, actual);
        Assert.Fail($"""
            The public API of {assembly.GetName().Name} differs from {ApprovedFile}:
            {Diff(approved.Split('\n'), actual.Split('\n'))}
            To see only the changed lines: git diff --no-index '{Path.Combine(AppContext.BaseDirectory, ApprovedFile)}' '{received}'
            If the change is intended, copy '{received}' over Core/{ApprovedFile} and review the diff.
            """);
    }

    private static string Diff(string[] approved, string[] actual)
    {
        var start = approved.Zip(actual).TakeWhile(static pair => string.Equals(pair.First, pair.Second, StringComparison.Ordinal)).Count();
        var end = approved.Skip(start).Reverse().Zip(actual.Skip(start).Reverse())
            .TakeWhile(static pair => string.Equals(pair.First, pair.Second, StringComparison.Ordinal)).Count();
        return string.Join(Environment.NewLine,
            [.. approved[start..^end].Select(static line => "- " + line), .. actual[start..^end].Select(static line => "+ " + line)]);
    }
}
