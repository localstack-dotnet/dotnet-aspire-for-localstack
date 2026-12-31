namespace LocalStack.Tools.Clones;

/// <summary>One area the clone gate scans.</summary>
/// <param name="Path">The repository-relative folder, which also names the area's baseline and reports.</param>
/// <param name="Ceiling">The highest duplicated-lines percentage allowed, or null when only the baseline applies.</param>
internal sealed record CloneScope(string Path, decimal? Ceiling)
{
    internal string Baseline => $"{CloneGate.DetectorFolder}/{Path}.baseline.json";
}
