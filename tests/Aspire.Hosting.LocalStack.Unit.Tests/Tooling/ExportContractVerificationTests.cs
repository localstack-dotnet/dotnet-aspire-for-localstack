using System.IO.Compression;
using System.Text.Json.Nodes;
using global::LocalStack.Tools;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class ExportContractVerificationTests
{
    private const string PackageId = "LocalStack.Aspire.Hosting";
    private const string PackageVersion = "17.0.0-export.0";

    [Test]
    public async Task DeriveExpectedContract_Follows_The_Hosting_Assembly_Public_Graph()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        await Assert.That(contract.BuilderEntries.Select(static e => e.CapabilityName))
            .IsEquivalentTo(["addFlociForAws", "addLocalStack"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        foreach (var entry in contract.BuilderEntries)
        {
            await Assert.That(entry.OptionsPropertyNames)
                .IsEquivalentTo(["AccessKeyId", "ConnectionStyle", "Enabled", "Region", "SecretAccessKey", "SessionToken"],
                    TUnit.Assertions.Enums.CollectionOrdering.Matching);
        }

        await Assert.That(contract.Resources.Select(static r => r.ResourceName))
            .IsEquivalentTo(["FlociAwsResource", "LocalStackResource"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var floci = contract.Resources[0];
        await Assert.That(floci.Methods.Select(static m => m.CapabilityName))
            .IsEquivalentTo(["withAWSSDKConfigReference", "withDataVolume", "withDockerSocket", "withEagerServices", "withLogLevel"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var resource = contract.Resources[1];
        await Assert.That(resource.ImplementsEnvironment).IsTrue();
        await Assert.That(resource.PropertyNames)
            .IsEquivalentTo(["IsEnabled", "PrimaryEndpoint"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(resource.Methods.Select(static m => m.CapabilityName))
            .IsEquivalentTo(
            [
                "withAWSSDKConfigReference",
                "withAuthToken",
                "withDockerSocket",
                "withEagerServices",
                "withLegacyRuntime",
                "withLogLevel",
            ], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        await Assert.That(contract.GenericExtensions.Select(static g => g.CapabilityName))
            .IsEquivalentTo(["withAwsConnectionStyle"], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        await Assert.That(contract.Enums.Select(static e => e.EnumName))
            .IsEquivalentTo(["AwsConnectionStyle", "AwsEmulatorService", "LogLevel"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(contract.Enums[0].Members)
            .IsEquivalentTo(["LocalStackClient", "AwsSdk", "Contained"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(contract.Enums[1].Members)
            .IsEquivalentTo(Enum.GetNames<AwsEmulatorService>(), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(contract.Enums[2].Members)
            .IsEquivalentTo(["Trace", "Debug", "Information", "Warning", "Error", "Critical", "None"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ValidateExport_Accepts_Complete_TypeScript_And_Go_Payloads()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsErrors = ValidateExport("typescript", BuildValidTypeScriptPayload(), contract);
        var goErrors = ValidateExport("go", BuildValidGoPayload(), contract);

        await Assert.That(tsErrors).IsEmpty();
        await Assert.That(goErrors).IsEmpty();
    }

    [Test]
    public async Task ValidateExport_Rejects_Missing_Resource_Member_In_TypeScript_And_Go()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsPayload = BuildValidTypeScriptPayload();
        RemoveMember(tsPayload, "interface", "LocalStackResource", "withDockerSocket");
        var tsErrors = ValidateExport("typescript", tsPayload, contract);
        await Assert.That(tsErrors).IsEquivalentTo(
            ["typescript: resource 'LocalStackResource' is missing expected member 'withDockerSocket' (from LocalStackResourceBuilderExtensions.WithDockerSocket)."],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var goPayload = BuildValidGoPayload();
        RemoveMember(goPayload, "interface", "LocalStackResource", "WithDockerSocket");
        var goErrors = ValidateExport("go", goPayload, contract);
        await Assert.That(goErrors).IsEquivalentTo(
            ["go: resource 'LocalStackResource' is missing expected member 'WithDockerSocket' (from LocalStackResourceBuilderExtensions.WithDockerSocket)."],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ValidateExport_Rejects_Missing_Resource_Property_And_Generic_Extension()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsPayload = BuildValidTypeScriptPayload();
        RemoveMember(tsPayload, "interface", "LocalStackResource", "isEnabled");
        RemoveMember(tsPayload, "augmentation", "ContainerResource", "withAwsConnectionStyle");
        var tsErrors = ValidateExport("typescript", tsPayload, contract);
        await Assert.That(tsErrors).IsEquivalentTo(
        [
            "typescript: resource 'LocalStackResource' is missing expected property 'isEnabled'.",
            "typescript: target 'ContainerResource' is missing expected generic extension 'withAwsConnectionStyle' (from AwsConnectionStyleExtensions.WithAwsConnectionStyle).",
            """typescript: actual targets for 'withAwsConnectionStyle': ["ExecutableResource","FlociAwsResource","LocalStackResource","ProjectResource"]""",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var goPayload = BuildValidGoPayload();
        RemoveMember(goPayload, "interface", "LocalStackResource", "PrimaryEndpoint");
        RemoveMember(goPayload, "augmentation", "ProjectResource", "WithAwsConnectionStyle");
        var goErrors = ValidateExport("go", goPayload, contract);
        await Assert.That(goErrors).IsEquivalentTo(
        [
            "go: resource 'LocalStackResource' is missing expected property 'PrimaryEndpoint'.",
            "go: target 'ProjectResource' is missing expected generic extension 'WithAwsConnectionStyle' (from AwsConnectionStyleExtensions.WithAwsConnectionStyle).",
            """go: actual targets for 'WithAwsConnectionStyle': ["ContainerResource","ExecutableResource","FlociAwsResource","LocalStackResource"]""",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("typescript", "withAwsConnectionStyle")]
    [Arguments("go", "WithAwsConnectionStyle")]
    public async Task ValidateExport_Rejects_A_Partial_Drop_On_An_Expanded_Target(string language, string method)
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);
        var payload = BuildValidPayload(language);
        RemoveMember(payload, "augmentation", "ExecutableResource", method);

        var errors = ValidateExport(language, payload, contract);

        await Assert.That(errors).IsEquivalentTo(
        [
            $"{language}: target 'ExecutableResource' is missing expected generic extension '{method}' (from AwsConnectionStyleExtensions.WithAwsConnectionStyle).",
            $"""{language}: actual targets for '{method}': ["ContainerResource","FlociAwsResource","LocalStackResource","ProjectResource"]""",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("typescript", "withAwsConnectionStyle")]
    [Arguments("go", "WithAwsConnectionStyle")]
    public async Task ValidateExport_Rejects_An_Unexpected_Expanded_Target(string language, string method)
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);
        var payload = BuildValidPayload(language);
        GetItems(payload).Add(new JsonObject { ["kind"] = "augmentation", ["name"] = "CSharpAppResource", ["members"] = Members(method) });

        var errors = ValidateExport(language, payload, contract);

        await Assert.That(errors).IsEquivalentTo(
        [
            $"{language}: target 'CSharpAppResource' has unexpected generic extension '{method}' (from AwsConnectionStyleExtensions.WithAwsConnectionStyle).",
            $"""{language}: actual targets for '{method}': ["CSharpAppResource","ContainerResource","ExecutableResource","FlociAwsResource","LocalStackResource","ProjectResource"]""",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("typescript", "withAwsConnectionStyle")]
    [Arguments("go", "WithAwsConnectionStyle")]
    public async Task ValidateExport_Rejects_A_Matching_Snapshot_Without_The_Required_Targets(string language, string method)
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);
        var payload = BuildValidPayload(language);
        RemoveMember(payload, "interface", "LocalStackResource", method);
        RemoveMember(payload, "interface", "FlociAwsResource", method);
        RemoveMember(payload, "augmentation", "ContainerResource", method);
        RemoveMember(payload, "augmentation", "ProjectResource", method);
        var snapshot = BuildTargetSnapshot();
        snapshot[language]![method] = new JsonArray(JsonValue.Create("ExecutableResource"));

        var errors = ValidateExport(language, payload, contract, snapshot);

        await Assert.That(errors).IsEquivalentTo(
            [$"{language}: snapshot for '{method}' is missing required targets: ContainerResource, ProjectResource, LocalStackResource."],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("typescript", "withLogLevel")]
    [Arguments("go", "WithLogLevel")]
    public async Task ValidateExport_Rejects_A_Floci_Log_Level_Without_Its_Foreign_Enum_And_Capability(string language, string method)
    {
        const string capability = "Aspire.Hosting.LocalStack/withFlociLogLevel";
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);
        var payload = BuildValidPayload(language);
        payload.Remove("declarations");
        var member = FindMember(payload, "interface", "FlociAwsResource", method);
        member.Remove("capabilityId");
        member["parameters"]![0]!["type"] = "string";
        var snapshot = BuildTargetSnapshot();
        snapshot["capabilityIds"] = new JsonArray(JsonValue.Create(capability));

        await Assert.That(ValidateExport(language, payload, contract, snapshot)).IsEquivalentTo(
        [
            $"{language}: 'FlociAwsResource.{method}' must take one 'LogLevel' parameter.",
            $"{language}: missing exported enum declaration 'Microsoft.Extensions.Logging.Abstractions:enum:LogLevel'.",
            $"{language}: missing snapshot capability '{capability}'.",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task VerifyPackedAssets_Rejects_A_Nuspec_Without_The_Polyglot_Tag(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("export-tag-");
        try
        {
            var archive = Path.Combine(directory.FullName, "candidate.nupkg");
            var package = await ZipFile.OpenAsync(archive, ZipArchiveMode.Create, cancellationToken);
            await using (package)
            {
                package.CreateEntry("lib/fixture-framework/Aspire.Hosting.LocalStack.dll");
                var spec = package.CreateEntry("candidate.nuspec");
                await using var stream = await spec.OpenAsync(cancellationToken);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(
                    """<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><tags>aspire nonpolyglot</tags></metadata></package>""".AsMemory(),
                    cancellationToken);
            }

            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => ExportContractVerification.VerifyPackedAssetsAsync(archive, ["fixture-framework"], cancellationToken));
            await Assert.That(error?.Message).IsEqualTo("Packed archive 'candidate.nupkg' is missing the 'polyglot' package tag.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task ValidateExport_Rejects_Missing_Or_NonOptional_Dto_Property()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsPayload = BuildValidTypeScriptPayload();
        RemoveMember(tsPayload, "dto", "LocalStackOptions", "sessionToken");
        FindMember(tsPayload, "dto", "LocalStackOptions", "enabled")["declaration"] = "enabled: boolean";
        var tsErrors = ValidateExport("typescript", tsPayload, contract);
        await Assert.That(tsErrors).IsEquivalentTo(
        [
            "typescript: DTO 'LocalStackOptions.enabled' must be optional, got 'enabled: boolean'.",
            "typescript: DTO 'LocalStackOptions' is missing expected property 'sessionToken'.",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var goPayload = BuildValidGoPayload();
        RemoveMember(goPayload, "dto", "LocalStackOptions", "SessionToken");
        var goEnabled = FindMember(goPayload, "dto", "LocalStackOptions", "Enabled");
        goEnabled["type"] = "bool";
        goEnabled["optional"] = false;
        var goErrors = ValidateExport("go", goPayload, contract);
        await Assert.That(goErrors).IsEquivalentTo(
        [
            "go: DTO 'LocalStackOptions.Enabled' must be an optional pointer field, got 'bool'.",
            "go: DTO 'LocalStackOptions' is missing expected property 'SessionToken'.",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ValidateExport_Rejects_Duplicate_Exported_Type_Names_And_Missing_Enum_Member()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsPayload = BuildValidTypeScriptPayload();
        GetItems(tsPayload).Add(new JsonObject
        {
            ["kind"] = "options",
            ["name"] = "LocalStackOptions",
            ["members"] = new JsonArray(),
        });
        RemoveMember(tsPayload, "enum", "AwsConnectionStyle", "Contained");

        var errors = ValidateExport("typescript", tsPayload, contract);

        await Assert.That(errors).IsEquivalentTo(
        [
            "typescript: duplicate exported type name 'LocalStackOptions' (kinds: dto, options).",
            "typescript: enum 'AwsConnectionStyle' is missing member 'Contained'.",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ValidateExport_Rejects_Envelope_Mismatches()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);
        var tsPayload = BuildValidTypeScriptPayload();
        tsPayload["schemaVersion"] = 2;
        tsPayload["language"] = "go";
        tsPayload["package"]!["version"] = "0.0.0";

        var errors = ValidateExport("typescript", tsPayload, contract);

        await Assert.That(errors).IsEquivalentTo(
        [
            "typescript: unexpected schemaVersion '2'.",
            "typescript: exported language 'go' does not match 'typescript'.",
            "typescript: exported package version '0.0.0' does not match '17.0.0-export.0'.",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    private static IReadOnlyList<string> ValidateExport(string language, JsonObject payload, ExpectedExportContract contract, JsonObject? snapshot = null) =>
        ExportContractVerification.ValidateExport(language, payload.ToJsonString(), contract, PackageId, PackageVersion, snapshot ?? BuildTargetSnapshot());

    private static JsonObject BuildTargetSnapshot() => new()
    {
        ["typescript"] = new JsonObject { ["withAwsConnectionStyle"] = SnapshotTargets() },
        ["go"] = new JsonObject { ["WithAwsConnectionStyle"] = SnapshotTargets() },
    };

    private static JsonArray SnapshotTargets() =>
        ["ProjectResource", "ExecutableResource", "LocalStackResource", "ContainerResource", "FlociAwsResource"];

    private static JsonObject BuildValidPayload(string language) =>
        string.Equals(language, "go", StringComparison.Ordinal) ? BuildValidGoPayload() : BuildValidTypeScriptPayload();

    private static JsonObject BuildValidTypeScriptPayload() => CompleteFlociPayload(new JsonObject
    {
        ["schemaVersion"] = 1,
        ["language"] = "typescript",
        ["package"] = new JsonObject { ["name"] = PackageId, ["version"] = PackageVersion },
        ["modules"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = PackageId,
                ["items"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["kind"] = "augmentation",
                        ["name"] = "DistributedApplicationBuilder",
                        ["members"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["name"] = "addLocalStack",
                                ["parameters"] = new JsonArray
                                {
                                    new JsonObject { ["name"] = "name", ["type"] = "string", ["optional"] = false },
                                    new JsonObject { ["name"] = "options", ["type"] = "LocalStackOptions", ["optional"] = true },
                                },
                            },
                        },
                    },
                    new JsonObject
                    {
                        ["kind"] = "dto",
                        ["name"] = "LocalStackOptions",
                        ["members"] = new JsonArray
                        {
                            TsDtoProp("enabled", "boolean | null"),
                            TsDtoProp("region", "string | null"),
                            TsDtoProp("accessKeyId", "string | null"),
                            TsDtoProp("secretAccessKey", "string | null"),
                            TsDtoProp("sessionToken", "string | null"),
                            TsDtoProp("connectionStyle", "AwsConnectionStyle | null"),
                        },
                    },
                    new JsonObject
                    {
                        ["kind"] = "interface",
                        ["name"] = "LocalStackResource",
                        ["members"] = Members(
                            "isEnabled", "primaryEndpoint", "withAwsConnectionStyle", "withAuthToken",
                             "withLegacyRuntime", "withEagerServices", "withDockerSocket", "withLogLevel", "withAWSSDKConfigReference"),
                    },
                    new JsonObject { ["kind"] = "augmentation", ["name"] = "ContainerResource", ["members"] = Members("withAwsConnectionStyle") },
                    new JsonObject { ["kind"] = "augmentation", ["name"] = "ProjectResource", ["members"] = Members("withAwsConnectionStyle") },
                    new JsonObject { ["kind"] = "augmentation", ["name"] = "ExecutableResource", ["members"] = Members("withAwsConnectionStyle") },
                    new JsonObject { ["kind"] = "enum", ["name"] = "AwsConnectionStyle", ["members"] = Members("LocalStackClient", "AwsSdk", "Contained") },
                },
            },
        },
    }, isGo: false);

    private static JsonObject BuildValidGoPayload() => CompleteFlociPayload(new JsonObject
    {
        ["schemaVersion"] = 1,
        ["language"] = "go",
        ["package"] = new JsonObject { ["name"] = PackageId, ["version"] = PackageVersion },
        ["modules"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = PackageId,
                ["items"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["kind"] = "augmentation",
                        ["name"] = "DistributedApplicationBuilder",
                        ["members"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["name"] = "AddLocalStack",
                                ["options"] = new JsonObject
                                {
                                    ["fields"] = new JsonArray
                                    {
                                        new JsonObject { ["name"] = "Options", ["type"] = "*LocalStackOptions", ["optional"] = true },
                                    },
                                },
                            },
                        },
                    },
                    new JsonObject
                    {
                        ["kind"] = "dto",
                        ["name"] = "LocalStackOptions",
                        ["members"] = new JsonArray
                        {
                            GoDtoField("Enabled", "*bool"),
                            GoDtoField("Region", "*string"),
                            GoDtoField("AccessKeyId", "*string"),
                            GoDtoField("SecretAccessKey", "*string"),
                            GoDtoField("SessionToken", "*string"),
                            GoDtoField("ConnectionStyle", "*AwsConnectionStyle"),
                        },
                    },
                    new JsonObject
                    {
                        ["kind"] = "interface",
                        ["name"] = "LocalStackResource",
                        ["members"] = Members(
                            "IsEnabled", "PrimaryEndpoint", "WithAwsConnectionStyle", "WithAuthToken",
                             "WithLegacyRuntime", "WithEagerServices", "WithDockerSocket", "WithLogLevel", "WithAWSSDKConfigReference"),
                    },
                    new JsonObject { ["kind"] = "augmentation", ["name"] = "ContainerResource", ["members"] = Members("WithAwsConnectionStyle") },
                    new JsonObject { ["kind"] = "augmentation", ["name"] = "ProjectResource", ["members"] = Members("WithAwsConnectionStyle") },
                    new JsonObject { ["kind"] = "augmentation", ["name"] = "ExecutableResource", ["members"] = Members("WithAwsConnectionStyle") },
                    new JsonObject
                    {
                        ["kind"] = "enum",
                        ["name"] = "AwsConnectionStyle",
                        ["members"] = Members("AwsConnectionStyleLocalStackClient", "AwsConnectionStyleAwsSdk", "AwsConnectionStyleContained"),
                    },
                },
            },
        },
    }, isGo: true);

    private static JsonObject CompleteFlociPayload(JsonObject payload, bool isGo)
    {
        var items = GetItems(payload);
        var builder = items.OfType<JsonObject>().Single(item => item["name"]?.GetValue<string>() == "DistributedApplicationBuilder");
        var builderMembers = builder["members"]!.AsArray();
        var flociEntry = builderMembers[0]!.DeepClone();
        flociEntry["name"] = isGo ? "AddFlociForAws" : "addFlociForAws";
        if (isGo)
        {
            flociEntry["options"]!["fields"]![0]!["type"] = "*FlociAwsOptions";
        }
        else
        {
            flociEntry["parameters"]![1]!["type"] = "FlociAwsOptions";
        }

        builderMembers.Add(flociEntry);
        var flociOptions = items.OfType<JsonObject>()
            .Single(item => item["name"]?.GetValue<string>() == "LocalStackOptions").DeepClone();
        flociOptions["name"] = "FlociAwsOptions";
        items.Add(flociOptions);
        items.Add(new JsonObject
        {
            ["kind"] = "interface",
            ["name"] = "FlociAwsResource",
            ["members"] = isGo
                ? Members("IsEnabled", "PrimaryEndpoint", "WithAwsConnectionStyle", "WithAWSSDKConfigReference", "WithDataVolume", "WithDockerSocket", "WithEagerServices", "WithLogLevel")
                : Members("isEnabled", "primaryEndpoint", "withAwsConnectionStyle", "withAWSSDKConfigReference", "withDataVolume", "withDockerSocket", "withEagerServices", "withLogLevel"),
        });
        items.Add(new JsonObject
        {
            ["kind"] = "enum",
            ["name"] = "AwsEmulatorService",
            ["members"] = Members([.. Enum.GetNames<AwsEmulatorService>().Select(name => isGo ? "AwsEmulatorService" + name : name)]),
        });
        var method = isGo ? "WithLogLevel" : "withLogLevel";
        var localLevel = FindMember(payload, "interface", "LocalStackResource", method);
        localLevel["parameters"] = new JsonArray(new JsonObject { ["name"] = "level", ["type"] = "LogLevel" });
        var flociLevel = FindMember(payload, "interface", "FlociAwsResource", method);
        flociLevel["parameters"] = localLevel["parameters"]!.DeepClone();
        flociLevel["capabilityId"] = "Aspire.Hosting.LocalStack/withFlociLogLevel";
        string[] levels = ["Trace", "Debug", "Information", "Warning", "Error", "Critical", "None"];
        payload["declarations"] = new JsonArray(new JsonObject
        {
            ["id"] = "Microsoft.Extensions.Logging.Abstractions:enum:LogLevel",
            ["content"] = string.Join('\n', levels.Select(level => isGo ? $"LogLevel{level} LogLevel = \"{level}\"" : $"{level} = \"{level}\",")),
        });
        return payload;
    }

    private static JsonObject TsDtoProp(string name, string type) => new()
    {
        ["name"] = name,
        ["declaration"] = $"{name}?: {type}",
    };

    private static JsonObject GoDtoField(string name, string type) => new()
    {
        ["name"] = name,
        ["type"] = type,
        ["optional"] = true,
    };

    private static JsonArray Members(params string[] names) =>
        [.. names.Select(static name => (JsonNode)new JsonObject { ["name"] = name })];

    private static JsonArray GetItems(JsonObject payload) =>
        payload["modules"]![0]!["items"]!.AsArray();

    private static JsonObject FindMember(JsonObject payload, string kind, string itemName, string memberName)
    {
        var item = GetItems(payload).OfType<JsonObject>().Single(i =>
            string.Equals(i["kind"]?.GetValue<string>(), kind, StringComparison.Ordinal)
            && string.Equals(i["name"]?.GetValue<string>(), itemName, StringComparison.Ordinal));
        return item["members"]!.AsArray().OfType<JsonObject>().Single(m =>
            string.Equals(m["name"]?.GetValue<string>(), memberName, StringComparison.Ordinal));
    }

    private static void RemoveMember(JsonObject payload, string kind, string itemName, string memberName)
    {
        var item = GetItems(payload).OfType<JsonObject>().Single(i =>
            string.Equals(i["kind"]?.GetValue<string>(), kind, StringComparison.Ordinal)
            && string.Equals(i["name"]?.GetValue<string>(), itemName, StringComparison.Ordinal));
        var members = item["members"]!.AsArray();
        var index = members.IndexOf(members.OfType<JsonObject>().Single(m =>
            string.Equals(m["name"]?.GetValue<string>(), memberName, StringComparison.Ordinal)));
        members.RemoveAt(index);
    }
}
