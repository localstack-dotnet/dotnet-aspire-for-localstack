using System.IO.Abstractions;
using LocalStack.Tools;
using Testably.Abstractions.Testing;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class TestRosterTests
{
    private readonly MockFileSystem _fileSystem = new();
    private readonly IDirectoryInfo _root;

    public TestRosterTests() => _root = _fileSystem.Directory.CreateTempSubdirectory("localstack-test-roster-tests-");

    [Test]
    [Arguments("nothing", null)]
    [Arguments("a missing framework", "Sample.Tests/net11.0: no report")]
    [Arguments("a run without tests", "net11.0.trx executed no test")]
    [Arguments("an unlisted run", "Sample.Tests/net12.0: net12.0.trx is not expected")]
    [Arguments("a second report", "Sample.Tests/net11.0: more than one report")]
    [Arguments("an unlisted project", "Forgotten.Tests.csproj: no pass lists this project")]
    [Arguments("an empty pass", "lists no modules for the pass 'unit'")]
    [Arguments("a module twice", "Sample.Tests/net11.0: the pass 'unit' lists this module 2 times")]
    [Arguments("an unknown pass", "nothing reads 'units'")]
    [Arguments("an unknown member", "nothing reads 'pases'")]
    public async Task Accepts_Only_The_Listed_Modules_With_Executed_Tests(string defect, string? expectedError)
    {
        var results = _root.CreateSubdirectory("results");
        var project = defect == "an unlisted project" ? "Forgotten.Tests" : "Sample.Tests";
        await _fileSystem.File.WriteAllTextAsync(Path.Combine(_root.CreateSubdirectory($"tests/{project}").FullName, $"{project}.csproj"), "<Project />");
        await _fileSystem.File.WriteAllTextAsync(Path.Combine(_root.FullName, "tests/test-roster.json"), defect switch
        {
            "an empty pass" => """{"passes":{"unit":[]}}""",
            "a module twice" => """{"passes":{"unit":["Sample.Tests/net10.0","Sample.Tests/net11.0","Sample.Tests/net11.0"]}}""",
            "an unknown pass" => """{"passes":{"unit":["Sample.Tests/net10.0","Sample.Tests/net11.0"],"units":[]}}""",
            "an unknown member" => """{"passes":{"unit":["Sample.Tests/net10.0","Sample.Tests/net11.0"]},"pases":{}}""",
            _ => """{"passes":{"unit":["Sample.Tests/net10.0","Sample.Tests/net11.0"]}}""",
        });
        await WriteReportAsync("net10.0.trx", "/build/Release/net10.0/Sample.Tests.dll", executed: 3);

        if (defect != "a missing framework")
        {
            await WriteReportAsync("net11.0.trx", @"D:\build\Release\net11.0\Sample.Tests.dll", executed: defect == "a run without tests" ? 0 : 3);
        }

        if (defect is "an unlisted run" or "a second report")
        {
            var framework = defect == "an unlisted run" ? "net12.0" : "net11.0";
            await WriteReportAsync("net12.0.trx", $"/build/Release/{framework}/Sample.Tests.dll", executed: 3);
        }

        var verify = async () => await new TestRoster(_fileSystem).VerifyAsync(_root.FullName, "unit", results.FullName, CancellationToken.None);

        if (expectedError is null)
        {
            await Assert.That(verify).ThrowsNothing();
        }
        else
        {
            await Assert.That(verify).ThrowsExactly<InvalidDataException>().And.HasMessageContaining(expectedError, StringComparison.Ordinal);
        }

        Task WriteReportAsync(string name, string assembly, int executed) => _fileSystem.File.WriteAllTextAsync(Path.Combine(results.FullName, name), $"""
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <TestDefinitions><UnitTest><TestMethod codeBase="{assembly}" /></UnitTest></TestDefinitions>
              <ResultSummary><Counters total="3" executed="{executed}" /></ResultSummary>
            </TestRun>
            """);
    }
}
