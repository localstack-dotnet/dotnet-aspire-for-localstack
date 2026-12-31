using System.Diagnostics;
using System.Globalization;
using System.IO.Abstractions;
using System.Text.Json.Nodes;

namespace LocalStack.Tools.Clones;

/// <summary>
/// Runs the pinned jscpd over every scope. A scope fails on a clone its committed baseline does not hold, on a baseline
/// entry that matches no clone any more, above its ceiling, and when the detector analyzed no file.
/// </summary>
internal sealed class CloneGate(IFileSystem fileSystem)
{
    internal const string DetectorFolder = "tools/jscpd";
    private const string DetectorEntryPoint = DetectorFolder + "/node_modules/jscpd/run-jscpd.js";
    private const string ReportName = "jscpd-report";
    private static readonly TimeSpan ScopeLimit = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The tests and tools ceilings are their measurement plus 0.25 points, rounded up to the next 0.5 %. They only fall.
    /// </summary>
    private static readonly CloneScope[] Scopes = [new("src", Ceiling: null), new("tools", 0.5m), new("tests", 5.0m)];

    /// <summary>
    /// The generated file holds one list for each LocalStack image. The lists look alike because the images do. A new image with other services
    /// changes them, and then the accepted clones would have to be accepted again.
    /// </summary>
    private const string TwoLikeLists = "**/LocalStackServiceCatalog.cs";

    /// <summary>Using directives and one-line argument guards carry no logic, so they never make a clone on their own.</summary>
    private static readonly string[] IgnoredCode =
    [
        @"(?m)^[ \t]*(global[ \t]+)?using[ \t]+(static[ \t]+)?([A-Za-z_][A-Za-z0-9_]*[ \t]*=[ \t]*)?[A-Za-z_][A-Za-z0-9_.]*[ \t]*;",
        @"(?m)^[ \t]*_[A-Za-z_][A-Za-z0-9_]*[ \t]*=[ \t]*[A-Za-z_][A-Za-z0-9_]*[ \t]*\?\?[ \t]*throw[ \t]+new[ \t]+ArgumentNullException\(nameof\([A-Za-z_][A-Za-z0-9_]*\)\);[ \t]*$",
        @"(?m)^[ \t]*ArgumentNullException\.ThrowIfNull\([A-Za-z_][A-Za-z0-9_]*\);[ \t]*$",
        @"(?m)^[ \t]*ArgumentException\.ThrowIfNullOrWhiteSpace\([A-Za-z_][A-Za-z0-9_]*\);[ \t]*$",
    ];

    internal async Task<int> RunAsync(string root, bool updateBaseline, string? reportDirectory, CancellationToken cancellationToken)
    {
        if (reportDirectory is not null)
        {
            return await RunAsync(root, updateBaseline, ToolApp.NewOutput(fileSystem, reportDirectory), ExecuteAsync, cancellationToken).ConfigureAwait(false);
        }

        var scratch = fileSystem.Directory.CreateTempSubdirectory("localstack-clones-");
        try
        {
            return await RunAsync(root, updateBaseline, scratch.FullName, ExecuteAsync, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }

        static Task<ProcessResult> ExecuteAsync(ProcessStartInfo info, CancellationToken token) =>
            ProcessRunner.RunAsync(info, null, null, echo: false, token);
    }

    internal async Task<int> RunAsync(string root, bool updateBaseline, string reports,
        Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> execute, CancellationToken cancellationToken)
    {
        if (!fileSystem.File.Exists(Path.Combine(root, DetectorEntryPoint)))
        {
            throw new InvalidOperationException($"The clone detector is not installed. Run: npm ci --prefix {DetectorFolder} --ignore-scripts");
        }

        var failures = new List<string>();
        foreach (var scope in Scopes)
        {
            var found = await CheckAsync(root, scope, updateBaseline, reports, execute, cancellationToken).ConfigureAwait(false);
            failures.AddRange(found);
        }

        if (failures.Count > 0)
        {
            await Console.Error.WriteLineAsync($"Clone gate failed:{Environment.NewLine}- {string.Join(Environment.NewLine + "- ", failures)}".AsMemory(),
                cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await Console.Out.WriteLineAsync((updateBaseline ? "Clone baselines updated." : "Clone gate passed.").AsMemory(), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private async Task<List<string>> CheckAsync(string root, CloneScope scope, bool updateBaseline, string reports,
        Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> execute, CancellationToken cancellationToken)
    {
        // jscpd starts from an empty baseline when the file is missing, and the message would then blame every accepted clone.
        if (!updateBaseline && !fileSystem.File.Exists(Path.Combine(root, scope.Baseline)))
        {
            throw new InvalidDataException($"The clone baseline {scope.Baseline} is missing. Restore it from Git.");
        }

        var accepted = fileSystem.File.Exists(Path.Combine(root, scope.Baseline)) ? await ReadBaselineAsync(root, scope, cancellationToken).ConfigureAwait(false) : [with(StringComparer.Ordinal)];
        var output = Path.Combine(reports, scope.Path);
        var result = await DetectAsync(root, scope, updateBaseline, output, execute, cancellationToken).ConfigureAwait(false);
        var reportPath = Path.Combine(output, ReportName + ".json");

        if (!fileSystem.File.Exists(reportPath))
        {
            throw new InvalidDataException($"jscpd wrote no report for {scope.Path}/ (exit code {result.ExitCode}): {result.Output.Trim()}");
        }

        var report = await ReadAsync(reportPath, cancellationToken).ConfigureAwait(false);
        var total = report["statistics"]!["total"]!;
        var percentage = total["percentage"]!.GetValue<double>();
        await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"{scope.Path}: {total["clones"]} clones, {total["duplicatedLines"]} of {total["lines"]} lines ({percentage:0.00} %), {total["newClones"]} new").AsMemory(),
            cancellationToken).ConfigureAwait(false);

        if (total["sources"]!.GetValue<int>() == 0)
        {
            return [$"{scope.Path}/: jscpd analyzed no file. Check the scope's path and the ignore patterns."];
        }

        var failures = new List<string>();
        var clones = await ReadClonesAsync(output, cancellationToken).ConfigureAwait(false);

        if (updateBaseline)
        {
            // The baseline holds only hashes, so this output is what a reviewer can judge.
            foreach (var clone in clones.SelectMany(group => group.Skip(accepted.GetValueOrDefault(group.Key))))
            {
                await Console.Out.WriteLineAsync($"accepted: {Range(scope, clone["locations"]![0]!)} <-> {Range(scope, clone["relatedLocations"]![0]!)}".AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            failures.AddRange(NewClones(scope, report));
            failures.AddRange(accepted.Where(entry => clones[entry.Key].Count() < entry.Value)
                .Select(entry => $"{scope.Baseline}: the entry {entry.Key} accepts {entry.Value} clones and {clones[entry.Key].Count()} exist. "
                    + "Run verify-clones --update-baseline and commit the file."));

            if (scope.Ceiling is { } ceiling && percentage > (double)ceiling)
            {
                failures.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{scope.Path}/: {percentage:0.00} % of the lines are duplicated and the ceiling is {ceiling} %. Remove duplication; the ceiling only falls."));
            }
        }

        if (failures.Count == 0 && result.ExitCode != 0)
        {
            failures.Add($"{scope.Path}/: jscpd failed with exit code {result.ExitCode}: {result.Output.Trim()}");
        }

        return failures;
    }

    private async Task<ProcessResult> DetectAsync(string root, CloneScope scope, bool updateBaseline, string output,
        Func<ProcessStartInfo, CancellationToken, Task<ProcessResult>> execute, CancellationToken cancellationToken)
    {
        var config = output + ".config.json";
        await fileSystem.File.WriteAllTextAsync(config, new JsonObject
        {
            ["ignore"] = new JsonArray("**/bin/**", "**/obj/**", "**/node_modules/**", TwoLikeLists),
            ["ignorePattern"] = new JsonArray([.. IgnoredCode.Select(static pattern => JsonValue.Create(pattern))]),
            ["format"] = new JsonArray("csharp"),
            ["minTokens"] = 50,
            ["reporters"] = new JsonArray("json", "sarif"),
            ["output"] = output,
        }.ToJsonString(), cancellationToken).ConfigureAwait(false);
        var info = ProcessRunner.Create("node", root,
        [
            DetectorEntryPoint, scope.Path, "--config", config, "--fail-on-empty", "--baseline", scope.Baseline,
            updateBaseline ? "--update-baseline" : "--fail-on-new-clones",
        ]);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ScopeLimit);
        try
        {
            return await execute(info, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"jscpd did not finish {scope.Path}/ within {ScopeLimit:c}.", exception);
        }
    }

    private static IEnumerable<string> NewClones(CloneScope scope, JsonNode report) =>
        report["duplicates"]!.AsArray()
            .Where(static clone => clone!["isNew"]!.GetValue<bool>())
            .Select(clone => $"new or changed clone ({clone!["tokens"]} tokens): {Fragment(scope, clone["firstFile"]!)} <-> {Fragment(scope, clone["secondFile"]!)}. "
                + "Give the shared code one owner.");

    /// <summary>jscpd names a file relative to the scanned folder.</summary>
    private static string Fragment(CloneScope scope, JsonNode file) =>
        $"{scope.Path}/{file["name"]!.GetValue<string>().Replace('\\', '/')}:{file["start"]}-{file["end"]}";

    /// <summary>A location of the SARIF report, which is relative to the scanned folder too.</summary>
    private static string Range(CloneScope scope, JsonNode location)
    {
        var place = location["physicalLocation"]!;
        return $"{scope.Path}/{place["artifactLocation"]!["uri"]}:{place["region"]!["startLine"]}-{place["region"]!["endLine"]}";
    }

    /// <summary>The SARIF report carries the fingerprints jscpd computes for the baseline.</summary>
    private async Task<ILookup<string, JsonNode>> ReadClonesAsync(string output, CancellationToken cancellationToken)
    {
        var sarif = await ReadAsync(Path.Combine(output, ReportName + ".sarif"), cancellationToken).ConfigureAwait(false);
        return sarif["runs"]!.AsArray().SelectMany(static run => run!["results"]!.AsArray())
            .ToLookup(static result => result!["partialFingerprints"]!["jscpdCloneHash/v1"]!.GetValue<string>(), static result => result!, StringComparer.Ordinal);
    }

    private async Task<Dictionary<string, int>> ReadBaselineAsync(string root, CloneScope scope, CancellationToken cancellationToken)
    {
        var baseline = await ReadAsync(Path.Combine(root, scope.Baseline), cancellationToken).ConfigureAwait(false);
        return baseline["fingerprints"]!.AsObject().ToDictionary(static entry => entry.Key, static entry => entry.Value!.GetValue<int>(), StringComparer.Ordinal);
    }

    private async Task<JsonNode> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var text = await fileSystem.File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonNode.Parse(text) ?? throw new InvalidDataException($"{path} is empty.");
    }
}
