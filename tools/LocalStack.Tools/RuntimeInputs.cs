using System.Text.Json.Nodes;

namespace LocalStack.Tools;

/// <summary>What the evidence of a run is checked against.</summary>
/// <param name="Manifest">The tests that must run, and the ones that may stay out.</param>
/// <param name="Images">The LocalStack images of both runtimes.</param>
internal sealed record RuntimeInputs(JsonNode Manifest, JsonNode Images);
