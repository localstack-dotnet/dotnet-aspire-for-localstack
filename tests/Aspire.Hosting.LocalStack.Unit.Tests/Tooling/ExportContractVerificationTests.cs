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
            .IsEquivalentTo(["addLocalStack"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(contract.BuilderEntries.Single().OptionsPropertyNames)
            .IsEquivalentTo(["AccessKeyId", "ConnectionStyle", "Enabled", "Region", "SecretAccessKey", "SessionToken"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching);

        await Assert.That(contract.Resources.Select(static r => r.ResourceName))
            .IsEquivalentTo(["LocalStackResource"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var resource = contract.Resources.Single();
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
            .IsEquivalentTo(["AwsConnectionStyle", "LocalStackLogLevel"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(contract.Enums[0].Members)
            .IsEquivalentTo(["LocalStackClient", "AwsSdk", "Contained"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(contract.Enums[1].Members)
            .IsEquivalentTo(["Trace", "TraceInternal", "Debug", "Info", "Warn", "Error", "Warning"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ValidateExport_Accepts_Complete_TypeScript_And_Go_Payloads()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsErrors = ExportContractVerification.ValidateExport("typescript", BuildValidTypeScriptPayload().ToJsonString(), contract, PackageId, PackageVersion);
        var goErrors = ExportContractVerification.ValidateExport("go", BuildValidGoPayload().ToJsonString(), contract, PackageId, PackageVersion);

        await Assert.That(tsErrors).IsEmpty();
        await Assert.That(goErrors).IsEmpty();
    }

    [Test]
    public async Task ValidateExport_Rejects_Missing_Resource_Member_In_TypeScript_And_Go()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsPayload = BuildValidTypeScriptPayload();
        RemoveMember(tsPayload, "interface", "LocalStackResource", "withDockerSocket");
        var tsErrors = ExportContractVerification.ValidateExport("typescript", tsPayload.ToJsonString(), contract, PackageId, PackageVersion);
        await Assert.That(tsErrors).IsEquivalentTo(
            ["typescript: resource 'LocalStackResource' is missing expected member 'withDockerSocket' (from LocalStackResourceBuilderExtensions.WithDockerSocket)."],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var goPayload = BuildValidGoPayload();
        RemoveMember(goPayload, "interface", "LocalStackResource", "WithDockerSocket");
        var goErrors = ExportContractVerification.ValidateExport("go", goPayload.ToJsonString(), contract, PackageId, PackageVersion);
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
        var tsErrors = ExportContractVerification.ValidateExport("typescript", tsPayload.ToJsonString(), contract, PackageId, PackageVersion);
        await Assert.That(tsErrors).IsEquivalentTo(
        [
            "typescript: resource 'LocalStackResource' is missing expected property 'isEnabled'.",
            "typescript: target 'ContainerResource' is missing expected generic extension 'withAwsConnectionStyle' (from AwsConnectionStyleExtensions.WithAwsConnectionStyle).",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var goPayload = BuildValidGoPayload();
        RemoveMember(goPayload, "interface", "LocalStackResource", "PrimaryEndpoint");
        RemoveMember(goPayload, "augmentation", "ProjectResource", "WithAwsConnectionStyle");
        var goErrors = ExportContractVerification.ValidateExport("go", goPayload.ToJsonString(), contract, PackageId, PackageVersion);
        await Assert.That(goErrors).IsEquivalentTo(
        [
            "go: resource 'LocalStackResource' is missing expected property 'PrimaryEndpoint'.",
            "go: target 'ProjectResource' is missing expected generic extension 'WithAwsConnectionStyle' (from AwsConnectionStyleExtensions.WithAwsConnectionStyle).",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ValidateExport_Rejects_Missing_Or_NonOptional_Dto_Property()
    {
        var contract = ExportContractVerification.DeriveExpectedContract(typeof(LocalStackResource).Assembly);

        var tsPayload = BuildValidTypeScriptPayload();
        RemoveMember(tsPayload, "dto", "LocalStackOptions", "sessionToken");
        FindMember(tsPayload, "dto", "LocalStackOptions", "enabled")["declaration"] = "enabled: boolean";
        var tsErrors = ExportContractVerification.ValidateExport("typescript", tsPayload.ToJsonString(), contract, PackageId, PackageVersion);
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
        var goErrors = ExportContractVerification.ValidateExport("go", goPayload.ToJsonString(), contract, PackageId, PackageVersion);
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

        var errors = ExportContractVerification.ValidateExport("typescript", tsPayload.ToJsonString(), contract, PackageId, PackageVersion);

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

        var errors = ExportContractVerification.ValidateExport("typescript", tsPayload.ToJsonString(), contract, PackageId, PackageVersion);

        await Assert.That(errors).IsEquivalentTo(
        [
            "typescript: unexpected schemaVersion '2'.",
            "typescript: exported language 'go' does not match 'typescript'.",
            "typescript: exported package version '0.0.0' does not match '17.0.0-export.0'.",
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    private static JsonObject BuildValidTypeScriptPayload() => new()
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
                    new JsonObject { ["kind"] = "enum", ["name"] = "AwsConnectionStyle", ["members"] = Members("LocalStackClient", "AwsSdk", "Contained") },
                    new JsonObject { ["kind"] = "enum", ["name"] = "LocalStackLogLevel", ["members"] = Members("Trace", "TraceInternal", "Debug", "Info", "Warn", "Error", "Warning") },
                },
            },
        },
    };

    private static JsonObject BuildValidGoPayload() => new()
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
                    new JsonObject
                    {
                        ["kind"] = "enum",
                        ["name"] = "AwsConnectionStyle",
                        ["members"] = Members("AwsConnectionStyleLocalStackClient", "AwsConnectionStyleAwsSdk", "AwsConnectionStyleContained"),
                    },
                    new JsonObject
                    {
                        ["kind"] = "enum",
                        ["name"] = "LocalStackLogLevel",
                        ["members"] = Members(
                            "LocalStackLogLevelTrace", "LocalStackLogLevelTraceInternal", "LocalStackLogLevelDebug",
                            "LocalStackLogLevelInfo", "LocalStackLogLevelWarn", "LocalStackLogLevelError", "LocalStackLogLevelWarning"),
                    },
                },
            },
        },
    };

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
