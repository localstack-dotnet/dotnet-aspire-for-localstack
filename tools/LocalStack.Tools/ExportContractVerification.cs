using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;

namespace LocalStack.Tools;

internal sealed record ExpectedBuilderEntry(string CapabilityName, IReadOnlyList<string> OptionsPropertyNames, string SourceMember);

internal sealed record ExpectedResourceMember(string CapabilityName, string SourceMember, string? EnumParameterType = null);

internal sealed record ExpectedResourceSurface(
    string ResourceName,
    bool ImplementsEnvironment,
    IReadOnlyList<string> PropertyNames,
    IReadOnlyList<ExpectedResourceMember> Methods);

internal sealed record ExpectedGenericExtension(string CapabilityName, string SourceMember);

internal sealed record ExpectedEnumSurface(string EnumName, IReadOnlyList<string> Members, string? ExternalAssembly = null);

internal sealed record ExpectedExportContract(
    IReadOnlyList<ExpectedBuilderEntry> BuilderEntries,
    IReadOnlyList<ExpectedResourceSurface> Resources,
    IReadOnlyList<ExpectedGenericExtension> GenericExtensions,
    IReadOnlyList<ExpectedEnumSurface> Enums);

internal static class ExportContractVerification
{
    private const string Library = "Aspire.Hosting.LocalStack.dll";
    private static readonly string[] SupportedLanguages = ["typescript", "go"];
    private static readonly string[] RequiredSnapshotTargets = ["ContainerResource", "ProjectResource", "LocalStackResource"];

    internal static async Task<int> RunAsync(string root, string outputPath, CancellationToken cancellationToken)
    {
        var snapshotPath = Path.Combine(root, "tools", "LocalStack.Tools", "ExportContractTargets.json");
        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(snapshotPath, cancellationToken).ConfigureAwait(false))?.AsObject()
            ?? throw new InvalidDataException($"Expected a JSON object in '{snapshotPath}'.");
        var project = Path.Combine(root, ToolApp.HostingProject);
        var properties = await ReadPackageMetadataAsync(project, cancellationToken).ConfigureAwait(false);
        var frameworks = properties.TargetFrameworks;
        var candidateVersion = $"{properties.VersionPrefix}-export.0";
        var output = ToolApp.NewOutput(outputPath);
        var scratch = Directory.CreateTempSubdirectory("localstack-export-");
        try
        {
            var feed = Path.Combine(scratch.FullName, "feed");
            var stage = Path.Combine(scratch.FullName, "stage");
            var packages = Path.Combine(scratch.FullName, "packages");
            Directory.CreateDirectory(feed);
            Directory.CreateDirectory(stage);
            Directory.CreateDirectory(packages);

            var archive = await PackCandidateAsync(root, project, feed, properties.PackageId, candidateVersion, output, cancellationToken).ConfigureAwait(false);
            await VerifyPackedAssetsAsync(archive, frameworks, cancellationToken).ConfigureAwait(false);
            await RestoreStageAsync(stage, feed, packages, frameworks[0], properties.PackageId, candidateVersion, output, cancellationToken).ConfigureAwait(false);

            var checksum = Path.Combine(
                packages,
                properties.PackageId.ToLowerInvariant(),
                candidateVersion.ToLowerInvariant(),
                $"{properties.PackageId.ToLowerInvariant()}.{candidateVersion.ToLowerInvariant()}.nupkg.sha512");
            await ConsumerVerification.VerifyPackageHashAsync(archive, checksum, cancellationToken).ConfigureAwait(false);

            var expected = DeriveExpectedContract(typeof(LocalStackResource).Assembly);
            var failures = new List<string>();
            var exportedFiles = new JsonObject();
            foreach (var language in SupportedLanguages)
            {
                var json = await ExportSdkAsync(root, packages, properties.AspireVersion, language, properties.PackageId, candidateVersion, output, cancellationToken)
                    .ConfigureAwait(false);
                var fileName = $"{language}.json";
                await File.WriteAllTextAsync(Path.Combine(output, fileName), json, cancellationToken).ConfigureAwait(false);
                exportedFiles[language] = fileName;
                failures.AddRange(ValidateExport(language, json, expected, properties.PackageId, candidateVersion, snapshot));
            }

            if (failures.Count > 0)
            {
                throw new InvalidDataException(
                    $"Polyglot SDK export contract failed with {failures.Count} violation(s):{Environment.NewLine}- {string.Join(Environment.NewLine + "- ", failures)}");
            }

            var evidence = new JsonObject
            {
                ["package_id"] = properties.PackageId,
                ["candidate_version"] = candidateVersion,
                ["aspire_cli_version"] = properties.AspireVersion,
                ["package_sha512_verified"] = true,
                ["exports"] = exportedFiles,
                ["builder_entries"] = expected.BuilderEntries.Count,
                ["resources"] = expected.Resources.Count,
                ["generic_extensions"] = expected.GenericExtensions.Count,
                ["enums"] = expected.Enums.Count,
            };
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), evidence.ToJsonString(), cancellationToken).ConfigureAwait(false);
            await Console.Out.WriteLineAsync(
                $"Verified TypeScript and Go ATS exports for {properties.PackageId}@{candidateVersion} ({expected.BuilderEntries.Count} entry, {expected.Resources.Count} resource, {expected.Enums.Count} enums).".AsMemory(),
                cancellationToken).ConfigureAwait(false);
            return 0;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    internal static ExpectedExportContract DeriveExpectedContract(Assembly hostingAssembly)
    {
        ArgumentNullException.ThrowIfNull(hostingAssembly);

        var exportedTypes = hostingAssembly.GetExportedTypes();
        var resources = exportedTypes
            .Where(static type => type.IsClass && !type.IsAbstract && typeof(IResource).IsAssignableFrom(type))
            .OrderBy(static type => type.Name, StringComparer.Ordinal)
            .ToArray();
        var resourceMethods = resources.ToDictionary(static r => r, static _ => new List<ExpectedResourceMember>());
        var builderEntries = new List<ExpectedBuilderEntry>();
        var genericExtensions = new List<ExpectedGenericExtension>();
        var discoveredEnums = new HashSet<Type>();

        var extensionMethods = exportedTypes
            .Where(static type => type.IsAbstract && type.IsSealed)
            .SelectMany(static type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(static method => method.IsDefined(typeof(ExtensionAttribute), inherit: false))
            .OrderBy(static method => method.DeclaringType!.Name, StringComparer.Ordinal)
            .ThenBy(static method => method.Name, StringComparer.Ordinal)
            .ThenBy(static method => method.GetParameters().Length)
            .ToArray();

        foreach (var method in extensionMethods)
        {
            var parameters = method.GetParameters();
            if (parameters.Length == 0)
            {
                continue;
            }

            var targetType = parameters[0].ParameterType;
            var sourceMember = $"{method.DeclaringType!.Name}.{method.Name}";
            if (targetType == typeof(IDistributedApplicationBuilder))
            {
                builderEntries.Add(BuildBuilderEntry(method, sourceMember, discoveredEnums));
                continue;
            }

            if (!TryGetResourceBuilderArgument(targetType, out var resourceArg))
            {
                continue;
            }

            if (resourceArg.IsGenericParameter)
            {
                if (IsCustomWithReferenceExtension(method, parameters))
                {
                    continue;
                }

                CollectEnumTypes(parameters.Skip(1).Select(static p => p.ParameterType), discoveredEnums);
                genericExtensions.Add(new ExpectedGenericExtension(ResolveExportName(method), sourceMember));
            }
            else if (resourceMethods.TryGetValue(resourceArg, out var list))
            {
                CollectEnumTypes(parameters.Skip(1).Select(static p => p.ParameterType), discoveredEnums);
                var parameterType = parameters is [_, { ParameterType: { IsEnum: true } enumType }] ? enumType.Name : null;
                list.Add(new ExpectedResourceMember(ResolveExportName(method), sourceMember, parameterType));
            }
        }

        var resourceSurfaces = BuildResourceSurfaces(resources, resourceMethods);
        ExpectedEnumSurface[] enumSurfaces =
        [
            .. discoveredEnums
                .OrderBy(static enumType => enumType.Name, StringComparer.Ordinal)
                .Select(enumType => new ExpectedEnumSurface(enumType.Name, Enum.GetNames(enumType),
                    enumType.Assembly == hostingAssembly ? null : enumType.Assembly.GetName().Name)),
        ];

        return new ExpectedExportContract(
            [.. builderEntries.OrderBy(static entry => entry.CapabilityName, StringComparer.Ordinal)],
            resourceSurfaces,
            [.. genericExtensions.OrderBy(static extension => extension.CapabilityName, StringComparer.Ordinal)],
            enumSurfaces);
    }

    private static ExpectedResourceSurface[] BuildResourceSurfaces(
        Type[] resources,
        Dictionary<Type, List<ExpectedResourceMember>> resourceMethods) =>
        [
            .. resources.Select(resource => new ExpectedResourceSurface(
                resource.Name,
                typeof(IResourceWithEnvironment).IsAssignableFrom(resource),
                [
                    .. resource.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                        .Select(static property => property.Name)
                        .OrderBy(static name => name, StringComparer.Ordinal),
                ],
                [.. resourceMethods[resource].OrderBy(static member => member.CapabilityName, StringComparer.Ordinal)])),
        ];

    internal static IReadOnlyList<string> ValidateExport(
        string language,
        string exportJson,
        ExpectedExportContract expected,
        string expectedPackageId,
        string expectedVersion,
        JsonObject snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportJson);
        ArgumentNullException.ThrowIfNull(expected);

        var errors = new List<string>();
        var root = JsonNode.Parse(exportJson)?.AsObject();
        if (root is null)
        {
            return [$"{language}: export output is not a JSON object."];
        }

        ValidateEnvelope(language, root, expectedPackageId, expectedVersion, errors);
        var module = root["modules"]?.AsArray()
            .OfType<JsonObject>()
            .FirstOrDefault(candidate => string.Equals(candidate["name"]?.GetValue<string>(), expectedPackageId, StringComparison.Ordinal));
        if (module is null)
        {
            errors.Add($"{language}: module '{expectedPackageId}' was not found in the exported API.");
            return errors;
        }

        var items = module["items"]?.AsArray().OfType<JsonObject>().ToArray() ?? [];
        CheckDuplicateItemNames(language, items, errors);

        var isGo = string.Equals(language, "go", StringComparison.Ordinal);
        ValidateBuilderEntries(language, isGo, items, expected.BuilderEntries, errors);
        ValidateResources(language, isGo, items, expected.Resources, errors);
        ValidateGenericExtensions(language, isGo, items, expected.GenericExtensions, snapshot[language]?.AsObject(), errors);
        ValidateEnums(language, isGo, items, root["declarations"]?.AsArray(), expected.Enums, errors);
        ValidateCapabilitySnapshot(language, items, snapshot["capabilityIds"]?.AsArray(), errors);
        return errors;
    }

    private static ExpectedBuilderEntry BuildBuilderEntry(
        MethodInfo method,
        string sourceMember,
        HashSet<Type> discoveredEnums)
    {
        var optionsProperties = new List<string>();
        foreach (var parameterType in method.GetParameters().Skip(1).Select(static parameter => parameter.ParameterType))
        {
            if (parameterType.IsGenericType && parameterType.GetGenericTypeDefinition() == typeof(Action<>))
            {
                var optionsType = parameterType.GetGenericArguments()[0];
                foreach (var property in optionsType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    optionsProperties.Add(property.Name);
                    CollectEnumTypes([property.PropertyType], discoveredEnums);
                }
            }
            else
            {
                CollectEnumTypes([parameterType], discoveredEnums);
            }
        }

        return new ExpectedBuilderEntry(
            ResolveExportName(method),
            [.. optionsProperties.OrderBy(static name => name, StringComparer.Ordinal)],
            sourceMember);
    }

    private static bool IsCustomWithReferenceExtension(MethodInfo method, ParameterInfo[] parameters)
    {
        if (!string.Equals(method.Name, "WithReference", StringComparison.Ordinal) || parameters.Length != 2)
        {
            return false;
        }

        if (!TryGetResourceBuilderArgument(parameters[1].ParameterType, out var sourceResource))
        {
            return false;
        }

        var customInterface = typeof(IResourceWithCustomWithReference<>).MakeGenericType(sourceResource);
        return customInterface.IsAssignableFrom(sourceResource);
    }

    private static bool TryGetResourceBuilderArgument(Type type, out Type resourceType)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IResourceBuilder<>))
        {
            resourceType = type.GetGenericArguments()[0];
            return true;
        }

        resourceType = null!;
        return false;
    }

    private static string ResolveExportName(MethodInfo method)
    {
        var exportAttribute = method.GetCustomAttribute<AspireExportAttribute>();
        var id = exportAttribute?.MethodName ?? exportAttribute?.Id;
        return string.IsNullOrWhiteSpace(id) ? ToCamelCase(method.Name) : id;
    }

    private static void CollectEnumTypes(IEnumerable<Type> types, HashSet<Type> discoveredEnums)
    {
        foreach (var candidate in types)
        {
            var unwrapped = Nullable.GetUnderlyingType(candidate) ?? candidate;
            if (unwrapped.IsArray && unwrapped.GetElementType() is { } elementType)
            {
                unwrapped = Nullable.GetUnderlyingType(elementType) ?? elementType;
            }

            if (unwrapped.IsEnum)
            {
                discoveredEnums.Add(unwrapped);
            }
        }
    }

    private static void ValidateEnvelope(
        string language,
        JsonObject root,
        string expectedPackageId,
        string expectedVersion,
        List<string> errors)
    {
        if (root["schemaVersion"]?.GetValue<int>() != 1)
        {
            errors.Add($"{language}: unexpected schemaVersion '{root["schemaVersion"]}'.");
        }

        if (!string.Equals(root["language"]?.GetValue<string>(), language, StringComparison.Ordinal))
        {
            errors.Add($"{language}: exported language '{root["language"]}' does not match '{language}'.");
        }

        var package = root["package"]?.AsObject();
        if (!string.Equals(package?["name"]?.GetValue<string>(), expectedPackageId, StringComparison.Ordinal))
        {
            errors.Add($"{language}: exported package name '{package?["name"]}' does not match '{expectedPackageId}'.");
        }

        if (!string.Equals(package?["version"]?.GetValue<string>(), expectedVersion, StringComparison.Ordinal))
        {
            errors.Add($"{language}: exported package version '{package?["version"]}' does not match '{expectedVersion}'.");
        }
    }

    private static void CheckDuplicateItemNames(string language, JsonObject[] items, List<string> errors)
    {
        var duplicates = items
            .GroupBy(static item => item["name"]?.GetValue<string>() ?? string.Empty, StringComparer.Ordinal)
            .Where(static group => !string.IsNullOrEmpty(group.Key) && group.Count() > 1);
        foreach (var group in duplicates)
        {
            var kinds = string.Join(", ", group.Select(static item => item["kind"]?.GetValue<string>() ?? "unknown"));
            errors.Add($"{language}: duplicate exported type name '{group.Key}' (kinds: {kinds}).");
        }
    }

    private static void ValidateBuilderEntries(
        string language,
        bool isGo,
        JsonObject[] items,
        IReadOnlyList<ExpectedBuilderEntry> entries,
        List<string> errors)
    {
        var builderItem = FindItem(items, "augmentation", "DistributedApplicationBuilder");
        var dtos = items
            .Where(static item => string.Equals(item["kind"]?.GetValue<string>(), "dto", StringComparison.Ordinal))
            .ToDictionary(static item => item["name"]?.GetValue<string>() ?? string.Empty, StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var expectedMethod = FormatName(entry.CapabilityName, isGo);
            var member = builderItem is null ? null : FindMember(builderItem, expectedMethod);
            if (member is null)
            {
                errors.Add($"{language}: DistributedApplicationBuilder is missing expected entry '{expectedMethod}' (from {entry.SourceMember}).");
                continue;
            }

            if (entry.OptionsPropertyNames.Count == 0)
            {
                continue;
            }

            var dtoName = ResolveOptionsDtoName(member, isGo);
            if (dtoName is null || !dtos.TryGetValue(dtoName, out var dtoItem))
            {
                errors.Add($"{language}: entry '{expectedMethod}' does not expose an exported options DTO (from {entry.SourceMember}).");
                continue;
            }

            ValidateDtoProperties(language, isGo, dtoName, dtoItem, entry.OptionsPropertyNames, errors);
        }
    }

    private static string? ResolveOptionsDtoName(JsonObject methodMember, bool isGo)
    {
        if (!isGo)
        {
            var optionalParam = methodMember["parameters"]?.AsArray()
                .OfType<JsonObject>()
                .FirstOrDefault(static p => p["optional"]?.GetValue<bool>() == true);
            return optionalParam?["type"]?.GetValue<string>();
        }

        var optionsField = methodMember["options"]?["fields"]?.AsArray()
            .OfType<JsonObject>()
            .FirstOrDefault(static f => string.Equals(f["name"]?.GetValue<string>(), "Options", StringComparison.Ordinal));
        return optionsField?["type"]?.GetValue<string>()?.TrimStart('*');
    }

    private static void ValidateDtoProperties(
        string language,
        bool isGo,
        string dtoName,
        JsonObject dtoItem,
        IReadOnlyList<string> expectedProperties,
        List<string> errors)
    {
        foreach (var propertyName in expectedProperties)
        {
            var projectedName = FormatName(propertyName, isGo);
            var member = FindMember(dtoItem, projectedName);
            if (member is null)
            {
                errors.Add($"{language}: DTO '{dtoName}' is missing expected property '{projectedName}'.");
                continue;
            }

            if (isGo)
            {
                var fieldType = member["type"]?.GetValue<string>() ?? string.Empty;
                var isOptional = member["optional"]?.GetValue<bool>() == true;
                if (!isOptional || fieldType.Length == 0 || fieldType[0] != '*')
                {
                    errors.Add($"{language}: DTO '{dtoName}.{projectedName}' must be an optional pointer field, got '{fieldType}'.");
                }
            }
            else
            {
                var declaration = member["declaration"]?.GetValue<string>() ?? string.Empty;
                if (!declaration.StartsWith($"{projectedName}?:", StringComparison.Ordinal))
                {
                    errors.Add($"{language}: DTO '{dtoName}.{projectedName}' must be optional, got '{declaration}'.");
                }
            }
        }
    }

    private static void ValidateResources(
        string language,
        bool isGo,
        JsonObject[] items,
        IReadOnlyList<ExpectedResourceSurface> resources,
        List<string> errors)
    {
        foreach (var resource in resources)
        {
            var item = FindItem(items, "interface", resource.ResourceName);
            if (item is null)
            {
                errors.Add($"{language}: missing exported resource interface '{resource.ResourceName}'.");
                continue;
            }

            foreach (var propertyName in resource.PropertyNames)
            {
                var projectedProperty = FormatName(propertyName, isGo);
                if (FindMember(item, projectedProperty) is null)
                {
                    errors.Add($"{language}: resource '{resource.ResourceName}' is missing expected property '{projectedProperty}'.");
                }
            }

            foreach (var method in resource.Methods)
            {
                var projectedMethod = FormatName(method.CapabilityName, isGo);
                var member = FindMember(item, projectedMethod);
                if (member is null)
                {
                    errors.Add($"{language}: resource '{resource.ResourceName}' is missing expected member '{projectedMethod}' (from {method.SourceMember}).");
                }
                else if (method.EnumParameterType is { } enumType
                    && (member["parameters"]?.AsArray() is not [{ } parameter]
                        || !string.Equals(parameter["type"]?.GetValue<string>(), enumType, StringComparison.Ordinal)))
                {
                    errors.Add($"{language}: '{resource.ResourceName}.{projectedMethod}' must take one '{enumType}' parameter.");
                }
            }
        }
    }

    private static void ValidateGenericExtensions(
        string language,
        bool isGo,
        JsonObject[] items,
        IReadOnlyList<ExpectedGenericExtension> extensions,
        JsonObject? snapshot,
        List<string> errors)
    {
        snapshot ??= [];
        if (snapshot.Count == 0 && extensions.Count == 0)
        {
            errors.Add($"{language}: the generic extension snapshot must contain {string.Join(", ", RequiredSnapshotTargets)}.");
            return;
        }

        var sourceMembers = extensions.ToDictionary(
            extension => FormatName(extension.CapabilityName, isGo), static extension => extension.SourceMember, StringComparer.Ordinal);
        var projectedMethods = sourceMembers.Keys.Union(snapshot.Select(static entry => entry.Key), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        foreach (var projectedMethod in projectedMethods)
        {
            var approvedTargets = (snapshot[projectedMethod]?.AsArray().OfType<JsonValue>()
                    .Select(static target => target.GetValue<string>()) ?? [])
                .ToHashSet(StringComparer.Ordinal);
            var missingAnchors = RequiredSnapshotTargets.Except(approvedTargets, StringComparer.Ordinal).ToArray();
            if (missingAnchors.Length > 0)
            {
                errors.Add($"{language}: snapshot for '{projectedMethod}' is missing required targets: {string.Join(", ", missingAnchors)}.");
            }

            var actualTargets = items
                .Where(item => item["kind"]?.GetValue<string>() is "augmentation" or "interface" && FindMember(item, projectedMethod) is not null)
                .Select(static item => item["name"]?.GetValue<string>())
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            var missingTargets = approvedTargets.Except(actualTargets, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var unexpectedTargets = actualTargets.Except(approvedTargets, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var source = sourceMembers.TryGetValue(projectedMethod, out var sourceMember) ? $" (from {sourceMember})" : string.Empty;
            foreach (var target in missingTargets)
            {
                errors.Add($"{language}: target '{target}' is missing expected generic extension '{projectedMethod}'{source}.");
            }

            foreach (var target in unexpectedTargets)
            {
                errors.Add($"{language}: target '{target}' has unexpected generic extension '{projectedMethod}'{source}.");
            }

            if (missingTargets.Length > 0 || unexpectedTargets.Length > 0)
            {
                JsonArray actualList = [.. actualTargets.Order(StringComparer.Ordinal).Select(static target => JsonValue.Create(target))];
                errors.Add($"{language}: actual targets for '{projectedMethod}': {actualList.ToJsonString()}");
            }
        }
    }

    private static void ValidateEnums(
        string language,
        bool isGo,
        JsonObject[] items,
        JsonArray? declarations,
        IReadOnlyList<ExpectedEnumSurface> enums,
        List<string> errors)
    {
        foreach (var expectedEnum in enums)
        {
            if (expectedEnum.ExternalAssembly is { } assembly)
            {
                var id = $"{assembly}:enum:{expectedEnum.EnumName}";
                var declaration = declarations?.OfType<JsonObject>()
                    .FirstOrDefault(item => string.Equals(item["id"]?.GetValue<string>(), id, StringComparison.Ordinal));
                var content = declaration?["content"]?.GetValue<string>();
                if (content is null)
                {
                    errors.Add($"{language}: missing exported enum declaration '{id}'.");
                    continue;
                }

                var lines = content.Split('\n', StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
                foreach (var member in expectedEnum.Members)
                {
                    var line = isGo
                        ? $"{expectedEnum.EnumName}{member} {expectedEnum.EnumName} = \"{member}\""
                        : $"{member} = \"{member}\",";
                    if (!lines.Contains(line))
                    {
                        errors.Add($"{language}: enum '{expectedEnum.EnumName}' is missing declaration for '{member}'.");
                    }
                }

                continue;
            }

            var item = FindItem(items, "enum", expectedEnum.EnumName);
            if (item is null)
            {
                errors.Add($"{language}: missing exported enum '{expectedEnum.EnumName}'.");
                continue;
            }

            foreach (var memberName in expectedEnum.Members)
            {
                var projectedMember = isGo ? expectedEnum.EnumName + memberName : memberName;
                if (FindMember(item, projectedMember) is null)
                {
                    errors.Add($"{language}: enum '{expectedEnum.EnumName}' is missing member '{projectedMember}'.");
                }
            }
        }
    }

    private static void ValidateCapabilitySnapshot(string language, JsonObject[] items, JsonArray? snapshot, List<string> errors)
    {
        var capabilities = items.SelectMany(static item => item["members"]?.AsArray().OfType<JsonObject>() ?? [])
            .Select(static member => member["capabilityId"]?.GetValue<string>())
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var requiredIds = snapshot?.OfType<JsonValue>().Select(static value => value.GetValue<string>()) ?? [];
        foreach (var id in requiredIds.Where(id => !capabilities.Contains(id)))
        {
            errors.Add($"{language}: missing snapshot capability '{id}'.");
        }
    }

    private static JsonObject? FindItem(JsonObject[] items, string kind, string name) =>
        items.FirstOrDefault(item =>
            string.Equals(item["kind"]?.GetValue<string>(), kind, StringComparison.Ordinal)
            && string.Equals(item["name"]?.GetValue<string>(), name, StringComparison.Ordinal));

    private static JsonObject? FindMember(JsonObject item, string name) =>
        item["members"]?.AsArray()
            .OfType<JsonObject>()
            .FirstOrDefault(member => string.Equals(member["name"]?.GetValue<string>(), name, StringComparison.Ordinal));

    private static string FormatName(string name, bool pascalCase) =>
        pascalCase ? ToPascalCase(name) : ToCamelCase(name);

    private static string ToCamelCase(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToLowerInvariant(value[0]) + value[1..];

    private static string ToPascalCase(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static async Task<(string PackageId, string VersionPrefix, string AspireVersion, string[] TargetFrameworks)> ReadPackageMetadataAsync(
        string project,
        CancellationToken cancellationToken)
    {
        var evaluation = await ToolApp.ReadProjectPropertyAsync(project, "PackageId,VersionPrefix,AspireVersion,TargetFrameworks", cancellationToken)
            .ConfigureAwait(false);
        var properties = JsonNode.Parse(evaluation)?["Properties"];
        var packageId = properties?["PackageId"]?.GetValue<string>();
        var versionPrefix = properties?["VersionPrefix"]?.GetValue<string>();
        var aspireVersion = properties?["AspireVersion"]?.GetValue<string>();
        var frameworks = properties?["TargetFrameworks"]?.GetValue<string>()
            ?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(versionPrefix)
            || string.IsNullOrWhiteSpace(aspireVersion) || frameworks is not { Length: > 0 })
        {
            throw new InvalidDataException($"Could not evaluate PackageId, VersionPrefix, AspireVersion, and TargetFrameworks for {project}.");
        }

        return (packageId, versionPrefix, aspireVersion, frameworks);
    }

    private static async Task<string> PackCandidateAsync(
        string root,
        string project,
        string feed,
        string packageId,
        string version,
        string output,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var info = ProcessRunner.Create("dotnet", root,
        [
            "pack", project, "--configuration", ToolApp.Configuration, "--output", feed, $"/p:PackageVersion={version}", "-nodeReuse:false",
        ]);
        var result = await ProcessRunner.RunAsync(info, null, Path.Combine(output, "pack.log"), echo: true, timeout.Token).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Packing {packageId}@{version} failed; see pack.log.");
        }

        var archive = Path.Combine(feed, $"{packageId}.{version}.nupkg");
        return File.Exists(archive) ? archive : throw new InvalidDataException($"Expected packed archive '{archive}' was not created.");
    }

    internal static async Task VerifyPackedAssetsAsync(string archive, string[] frameworks, CancellationToken cancellationToken)
    {
        var package = await ZipFile.OpenReadAsync(archive, cancellationToken).ConfigureAwait(false);
        await using var lifetime = package.ConfigureAwait(false);
        foreach (var framework in frameworks)
        {
            var expectedEntry = $"lib/{framework}/{Library}";
            if (package.GetEntry(expectedEntry) is null)
            {
                throw new InvalidDataException($"Packed archive '{Path.GetFileName(archive)}' is missing '{expectedEntry}'.");
            }
        }

        var spec = package.Entries.SingleOrDefault(static entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal))
            ?? throw new InvalidDataException($"Packed archive '{Path.GetFileName(archive)}' is missing its nuspec.");
        var stream = await spec.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var streamLifetime = stream.ConfigureAwait(false);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        var ns = document.Root?.Name.Namespace ?? XNamespace.None;
        var tags = document.Root?.Element(ns + "metadata")?.Element(ns + "tags")?.Value;
        if (tags?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("polyglot", StringComparer.Ordinal) != true)
        {
            throw new InvalidDataException($"Packed archive '{Path.GetFileName(archive)}' is missing the 'polyglot' package tag.");
        }
    }

    private static async Task RestoreStageAsync(
        string stage,
        string feed,
        string packages,
        string framework,
        string packageId,
        string version,
        string output,
        CancellationToken cancellationToken)
    {
        var projectPath = Path.Combine(stage, "Stage.csproj");
        var stageProject = new XDocument(
            new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                new XElement("PropertyGroup",
                    new XElement("TargetFramework", framework),
                    new XElement("ImportDirectoryBuildProps", "false"),
                    new XElement("ImportDirectoryBuildTargets", "false")),
                new XElement("ItemGroup",
                    new XElement("PackageReference", new XAttribute("Include", packageId), new XAttribute("Version", version)))));
        await File.WriteAllTextAsync(projectPath, stageProject.ToString(), cancellationToken).ConfigureAwait(false);

        var info = await ConsumerVerification.CreateCandidateRestoreAsync(stage, feed, packages, [projectPath, "-nodeReuse:false"], cancellationToken)
            .ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var result = await ProcessRunner.RunAsync(info, null, Path.Combine(output, "restore.log"), echo: true, timeout.Token).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Restoring candidate {packageId}@{version} into isolated cache failed; see restore.log.");
        }
    }

    private static async Task<string> ExportSdkAsync(
        string root,
        string packages,
        string aspireVersion,
        string language,
        string packageId,
        string version,
        string output,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var info = ProcessRunner.Create("dotnet", root,
        [
            "dnx", "--yes", $"aspire.cli@{aspireVersion}", "--", "sdk", "export",
            "--language", language, "--package", $"{packageId}@{version}", "--non-interactive", "--nologo",
        ]);
        info.Environment["NUGET_PACKAGES"] = packages;
        var result = await ProcessRunner.RunWithStreamsAsync(info, null, Path.Combine(output, $"export-{language}.log"), echo: false, timeout.Token).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"aspire sdk export --language {language} --package {packageId}@{version} exited with code {result.ExitCode}.{Environment.NewLine}{result.StandardOutput}{result.StandardError}");
        }

        return result.StandardOutput.Trim();
    }
}
