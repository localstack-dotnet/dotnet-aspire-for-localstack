using System.IO.Abstractions;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalStack.Tools;

/// <summary>
/// Compares the test reports of a pass with the committed list of modules that must run in it. The list is written by hand:
/// a list derived from the projects would shrink together with the coverage it guards.
/// </summary>
internal sealed class TestRoster(IFileSystem fileSystem)
{
    private const string RosterFile = "tests/test-roster.json";
    private static readonly string[] Passes = ["unit", "legacy", "azure-floci", "azure-localstack"];
    private static readonly char[] PathSeparators = ['/', '\\'];

    internal async Task<int> VerifyAsync(string root, string pass, string results, CancellationToken cancellationToken)
    {
        var roster = await fileSystem.File.ReadAllTextAsync(Path.Combine(root, RosterFile), cancellationToken).ConfigureAwait(false);
        var document = JsonNode.Parse(roster)?.AsObject();
        var passes = document?["passes"]?.AsObject()
            ?? throw new InvalidDataException($"{RosterFile} lists no passes.");

        if (document.Select(static member => member.Key).Where(static name => name != "passes")
                .Concat(passes.Select(static entry => entry.Key).Except(Passes, StringComparer.Ordinal)).FirstOrDefault() is { } unknown)
        {
            throw new InvalidDataException($"{RosterFile}: nothing reads '{unknown}'. Correct the name. The passes are {string.Join(", ", Passes)}.");
        }

        if (passes[pass]?.AsArray() is not { Count: > 0 } entries)
        {
            throw new InvalidDataException($"{RosterFile} lists no modules for the pass '{pass}'.");
        }

        var failures = new List<string>();
        var listedProjects = passes.SelectMany(static entry => entry.Value!.AsArray())
            .Select(static module => module!.GetValue<string>().Split('/')[0]).ToHashSet(StringComparer.Ordinal);
        failures.AddRange(fileSystem.Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.Tests.csproj", SearchOption.AllDirectories)
            .Where(project => !listedProjects.Contains(Path.GetFileNameWithoutExtension(project)))
            .Select(project => $"{Path.GetRelativePath(root, project)}: no pass lists this project. Add it to {RosterFile} and to the pass that runs it."));

        var expected = entries.Select(static module => module!.GetValue<string>()).ToArray();
        failures.AddRange(expected.CountBy(static module => module, StringComparer.Ordinal).Where(static module => module.Value > 1)
            .Select(module => $"{module.Key}: the pass '{pass}' lists this module {module.Value} times. Delete the copies, or correct the one that means another module."));
        var runs = await ReadRunsAsync(results, cancellationToken).ConfigureAwait(false);
        foreach (var module in expected.Except(runs.Select(static run => run.Module), StringComparer.Ordinal))
        {
            failures.Add($"{module}: no report under {results}. Run the module, or remove it from {RosterFile} when it is gone on purpose.");
        }

        failures.AddRange(runs.ExceptBy(expected, static run => run.Module, StringComparer.Ordinal)
            .Select(run => $"{run.Module}: {run.Report} is not expected in the pass '{pass}'. Add the module to {RosterFile}."));
        failures.AddRange(runs.GroupBy(static run => run.Module, StringComparer.Ordinal).Where(static group => group.Skip(1).Any())
            .Select(static group => $"{group.Key}: more than one report: {string.Join(", ", group.Select(static run => run.Report))}. Use a new results directory."));

        if (failures.Count > 0)
        {
            throw new InvalidDataException($"The '{pass}' reports do not match {RosterFile}:{Environment.NewLine}- {string.Join(Environment.NewLine + "- ", failures)}");
        }

        await Console.Out.WriteLineAsync($"Test roster '{pass}': {string.Join(", ", runs.Select(static run => $"{run.Module} executed {run.Executed}"))}.".AsMemory(),
            cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private async Task<List<ModuleRun>> ReadRunsAsync(string results, CancellationToken cancellationToken)
    {
        var runs = new List<ModuleRun>();
        foreach (var path in fileSystem.Directory.EnumerateFiles(results, "*.trx", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var content = await fileSystem.File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var document = XDocument.Parse(content);
            var trx = document.Root!.Name.Namespace;
            // The test platform writes the assembly as .../<framework>/<assembly>.dll with the separators of its own system.
            var assembly = document.Descendants(trx + "TestMethod").FirstOrDefault()?.Attribute("codeBase")?.Value.Split(PathSeparators);
            var executed = (int?)document.Descendants(trx + "Counters").SingleOrDefault()?.Attribute("executed") ?? 0;
            var report = Path.GetRelativePath(results, path);

            if (executed == 0 || assembly is not [.., var framework, var file])
            {
                throw new InvalidDataException($"{report} executed no test. Fix the test discovery or the filter of the pass.");
            }

            runs.Add(new ModuleRun($"{Path.GetFileNameWithoutExtension(file)}/{framework}", report, executed));
        }

        return runs;
    }

    private sealed record ModuleRun(string Module, string Report, int Executed);
}
