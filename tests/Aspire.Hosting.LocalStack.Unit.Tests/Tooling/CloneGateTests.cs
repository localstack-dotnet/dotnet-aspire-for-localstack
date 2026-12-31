using System.Diagnostics;
using System.IO.Abstractions;
using System.Text.Json.Nodes;
using LocalStack.Tools;
using LocalStack.Tools.Clones;
using Testably.Abstractions.Testing;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class CloneGateTests
{
    private const string Detector = "tools/jscpd/node_modules/jscpd/run-jscpd.js";
    private readonly MockFileSystem _fileSystem = new();
    private readonly IDirectoryInfo _root;

    public CloneGateTests() => _root = _fileSystem.Directory.CreateTempSubdirectory("localstack-clone-gate-tests-");

    [Test]
    [Arguments("nothing", true)]
    [Arguments("a new clone", false)]
    [Arguments("a baseline entry without a clone", false)]
    [Arguments("a percentage above the ceiling", false)]
    [Arguments("an empty scan", false)]
    [Arguments("a detector failure", false)]
    [Arguments("no report", false)]
    [Arguments("no baseline", false)]
    [Arguments("no detector", false)]
    public async Task Passes_Only_When_Every_Scope_Was_Checked_And_Is_Clean(string defect, bool passes)
    {
        _fileSystem.Directory.CreateDirectory(Path.Combine(_root.FullName, Path.GetDirectoryName(Detector)!));

        if (defect != "no detector")
        {
            await _fileSystem.File.WriteAllTextAsync(Path.Combine(_root.FullName, Detector), string.Empty);
        }

        string[] scopes = defect == "no baseline" ? ["src", "tools"] : ["src", "tools", "tests"];
        foreach (var scope in scopes)
        {
            await _fileSystem.File.WriteAllTextAsync(Path.Combine(_root.FullName, $"tools/jscpd/{scope}.baseline.json"), """{"version":1,"fingerprints":{"accepted":1}}""");
        }

        var gate = async () => await new CloneGate(_fileSystem).RunAsync(_root.FullName, updateBaseline: false, _root.CreateSubdirectory("reports").FullName,
            (info, _) => DetectAsync(info, defect), CancellationToken.None);

        if (defect.StartsWith("no ", StringComparison.Ordinal))
        {
            await Assert.That(gate).Throws<Exception>().And.HasMessageContaining(defect == "no detector" ? "npm ci" : "tests", StringComparison.Ordinal);
        }
        else
        {
            var exitCode = await gate();
            await Assert.That(exitCode).IsEqualTo(passes ? 0 : 1);
        }
    }

    /// <summary>Behaves like jscpd for the arguments it receives: without the gate arguments it reports no clone as new and exits with 0.</summary>
    private async Task<ProcessResult> DetectAsync(ProcessStartInfo info, string defect)
    {
        var arguments = info.ArgumentList;
        // Only the last scope carries the defect, so a gate that stops early or drops a scope passes and fails this test.
        var active = arguments[1] == "tests" ? defect : "nothing";
        var configFile = await _fileSystem.File.ReadAllTextAsync(arguments[arguments.IndexOf("--config") + 1]);
        var config = JsonNode.Parse(configFile)!;
        var output = _fileSystem.Directory.CreateDirectory(config["output"]!.GetValue<string>()).FullName;

        if (active == "no report")
        {
            return new ProcessResult(0, string.Empty, string.Empty);
        }

        var isNew = active == "a new clone" && arguments.Contains("--fail-on-new-clones")
            && arguments[arguments.IndexOf("--baseline") + 1] == "tools/jscpd/tests.baseline.json";
        var report = new JsonObject
        {
            ["duplicates"] = new JsonArray(new JsonObject
            {
                ["isNew"] = isNew,
                ["tokens"] = 60,
                ["firstFile"] = new JsonObject { ["name"] = "First.cs", ["start"] = 1, ["end"] = 9 },
                ["secondFile"] = new JsonObject { ["name"] = "Second.cs", ["start"] = 2, ["end"] = 10 },
            }),
            ["statistics"] = new JsonObject
            {
                ["total"] = new JsonObject
                {
                    ["clones"] = 1,
                    ["duplicatedLines"] = 1,
                    ["lines"] = 1000,
                    ["newClones"] = isNew ? 1 : 0,
                    ["percentage"] = active == "a percentage above the ceiling" ? 99.0 : 0.1,
                    ["sources"] = active == "an empty scan" ? 0 : 2,
                },
            },
        };
        var fingerprint = active == "a baseline entry without a clone" ? "another" : "accepted";
        await _fileSystem.File.WriteAllTextAsync(Path.Combine(output, "jscpd-report.json"), report.ToJsonString());
        await _fileSystem.File.WriteAllTextAsync(Path.Combine(output, "jscpd-report.sarif"),
            $$$"""{"runs":[{"results":[{"partialFingerprints":{"jscpdCloneHash/v1":"{{{fingerprint}}}"}}]}]}""");
        return new ProcessResult(isNew || active == "a detector failure" ? 1 : 0, string.Empty, string.Empty);
    }
}
