using System.IO.Abstractions;
using System.Text.Json.Nodes;

namespace LocalStack.Tools;

internal sealed class CdkTemplateVerification(IFileSystem fileSystem)
{
    internal async Task<string> VerifyAsync(string root, CancellationToken cancellationToken)
    {
        var tooling = Path.Combine(root, "tools", "cdk");
        var manifest = await fileSystem.File.ReadAllTextAsync(Path.Combine(tooling, "package.json"), cancellationToken).ConfigureAwait(false);
        var pinned = JsonNode.Parse(manifest)?["dependencies"]?["aws-cdk"]?.GetValue<string>();

        if (string.IsNullOrWhiteSpace(pinned))
        {
            throw new InvalidDataException("The CDK tooling manifest must pin aws-cdk.");
        }

        var package = Path.Combine(tooling, "node_modules", "aws-cdk");
        var packageManifest = Path.Combine(package, "package.json");

        if (!fileSystem.File.Exists(packageManifest))
        {
            throw new InvalidOperationException("The pinned AWS CDK CLI is not installed. Run npm ci --prefix tools/cdk --ignore-scripts.");
        }

        var installedManifest = await fileSystem.File.ReadAllTextAsync(packageManifest, cancellationToken).ConfigureAwait(false);
        var installed = JsonNode.Parse(installedManifest);
        var version = installed?["version"]?.GetValue<string>();

        if (installed?["name"]?.GetValue<string>() != "aws-cdk" || !string.Equals(pinned, version, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The installed aws-cdk version does not match the exact pin '{pinned}'. Run npm ci --prefix tools/cdk --ignore-scripts.");
        }

        var upstream = Path.Combine(package, "lib", "api", "bootstrap", "bootstrap-template.yaml");
        var embedded = Path.Combine(root, "src", "Aspire.Hosting.LocalStack", "Aws", "Cdk", "cdk-bootstrap.template");
        var expected = await fileSystem.File.ReadAllBytesAsync(upstream, cancellationToken).ConfigureAwait(false);
        var actual = await fileSystem.File.ReadAllBytesAsync(embedded, cancellationToken).ConfigureAwait(false);

        if (!actual.AsSpan().SequenceEqual(expected))
        {
            throw new InvalidDataException($"The embedded CDK bootstrap template differs from the installed aws-cdk {version} template.");
        }

        var notices = await fileSystem.File.ReadAllTextAsync(Path.Combine(root, "THIRD-PARTY-NOTICES.md"), cancellationToken).ConfigureAwait(false);

        if (!notices.Contains($"`aws-cdk` {pinned}\n", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"THIRD-PARTY-NOTICES.md must name `aws-cdk` {pinned}, whose template is embedded. Compare its NOTICE and LICENSE too.");
        }

        return pinned;
    }
}
