using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed partial class BlueprintRegistryTests
{
    public static IEnumerable<object[]> Blueprints => BlueprintRegistry.All.Select(blueprint => new object[] { blueprint.Key, blueprint.Version });

    // The hash only ties the bytes to the registry entry; BicepRecompileTests proves Bicep produced them.
    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachEmbeddedTemplateMatchesItsRecordedSha256(string key, int version)
    {
        var blueprint = Find(key, version);

        var hash = Convert.ToHexStringLower(SHA256.HashData(Blueprint.ReadResource(blueprint.TemplateResourceName)));

        Assert.AreEqual(blueprint.TemplateSha256, hash);
    }

    // Catches a change to the compiled JSON, even without Bicep, unless the same PR edits the snapshot too:
    // a reviewer must read every snapshot diff.
    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachTemplatesResourcesMatchTheirReviewedSnapshot(string key, int version)
    {
        var blueprint = Find(key, version);
        using var template = JsonDocument.Parse(blueprint.ReadTemplateJson());
        using var reviewed = JsonDocument.Parse(File.ReadAllText(Path.Combine(BlueprintFiles.ReviewedFolder, $"{key}.v{version}.resources.json")));

        var resources = template.RootElement.GetProperty("resources");

        Assert.IsTrue(
            JsonElement.DeepEquals(reviewed.RootElement, resources),
            $"The compiled resources of {key} v{version} differ from the reviewed snapshot: review the change, then update the snapshot.");
    }

    // InternalsVisibleTo still lets the Application and the test projects build one.
    [TestMethod]
    public void BlueprintHasNoPublicOrProtectedConstructor()
    {
        var constructors = typeof(Blueprint).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.IsNotEmpty(constructors);
        Assert.IsTrue(constructors.All(constructor => constructor.IsAssembly), "Every Blueprint constructor must be internal.");
    }

    [TestMethod]
    public void ATemplateWhoseBytesDoNotMatchTheRecordedHashIsNeverRead()
    {
        var source = BlueprintRegistry.StoragePrivate;
        var tampered = new Blueprint
        {
            Key = source.Key,
            Version = source.Version,
            Title = source.Title,
            EnvironmentKinds = source.EnvironmentKinds,
            Fields = source.Fields,
            InstanceField = source.InstanceField,
            AllowList = source.AllowList,
            TemplateSha256 = new string('0', 64),
        };

        Assert.ThrowsExactly<InvalidOperationException>(tampered.ReadTemplateJson);
    }

    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachTemplateWasCompiledByThePinnedBicepVersion(string key, int version)
    {
        using var template = JsonDocument.Parse(Find(key, version).ReadTemplateJson());

        var generator = template.RootElement.GetProperty("metadata").GetProperty("_generator");

        Assert.AreEqual("bicep", generator.GetProperty("name").GetString());
        Assert.StartsWith(BlueprintFiles.PinnedBicepVersion + ".", generator.GetProperty("version").GetString()!);
    }

    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void TheEmbeddedBicepIsTheRepositoryFile(string key, int version)
    {
        var blueprint = Find(key, version);
        var file = Path.Combine(BlueprintFiles.TemplatesFolder, blueprint.BicepResourceName["Blueprints/".Length..]);

        CollectionAssert.AreEqual(File.ReadAllBytes(file), Blueprint.ReadResource(blueprint.BicepResourceName));
    }

    // An orphan file would be a template the registry never names, gates or hashes.
    [TestMethod]
    public void EveryEmbeddedBlueprintFileBelongsToARegistryEntry()
    {
        var embedded = typeof(Blueprint).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("Blueprints/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        var named = BlueprintRegistry.All
            .SelectMany(blueprint => new[] { blueprint.BicepResourceName, blueprint.TemplateResourceName })
            .Order(StringComparer.Ordinal);
        var inFolder = Directory.EnumerateFiles(BlueprintFiles.TemplatesFolder)
            .Select(Path.GetFileName)
            .Where(name => name!.EndsWith(".bicep", StringComparison.Ordinal) || name.EndsWith(".json", StringComparison.Ordinal))
            .Select(name => "Blueprints/" + name)
            .Order(StringComparer.Ordinal);

        CollectionAssert.AreEqual(named.ToList(), embedded.ToList());
        CollectionAssert.AreEqual(named.ToList(), inFolder.ToList());
    }

    [TestMethod]
    public void KeysAreLowerCaseSlugsAndEachKeyAndVersionIsUnique()
    {
        foreach (var blueprint in BlueprintRegistry.All)
        {
            Assert.IsTrue(KeyPattern().IsMatch(blueprint.Key), blueprint.Key);
            Assert.IsGreaterThanOrEqualTo(1, blueprint.Version);
            Assert.IsNotEmpty(blueprint.EnvironmentKinds);
        }

        Assert.HasCount(BlueprintRegistry.All.Count, BlueprintRegistry.All.Select(blueprint => (blueprint.Key, blueprint.Version)).Distinct());
    }

    // The requester can only reach the template through the schema, and the platform's own values through their fixed names.
    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void TheTemplateTakesExactlyTheSchemaFieldsAndThePlatformParametersWithTheSameLimits(string key, int version)
    {
        var blueprint = Find(key, version);
        using var template = JsonDocument.Parse(blueprint.ReadTemplateJson());
        var parameters = template.RootElement.GetProperty("parameters").EnumerateObject().ToDictionary(parameter => parameter.Name, parameter => parameter.Value, StringComparer.Ordinal);

        CollectionAssert.AreEquivalent(
            blueprint.Fields.Select(field => field.Name).Concat(PlatformParameters.Names).ToList(),
            parameters.Keys.ToList());
        foreach (var field in blueprint.Fields)
        {
            var parameter = parameters[field.Name];
            Assert.IsFalse(parameter.TryGetProperty("defaultValue", out _), $"{field.Name} must come from the requester, never a template default.");
            switch (field)
            {
                case TextField text:
                    Assert.AreEqual("string", parameter.GetProperty("type").GetString(), field.Name);
                    Assert.AreEqual(text.MinLength, parameter.GetProperty("minLength").GetInt32(), field.Name);
                    Assert.AreEqual(text.MaxLength, parameter.GetProperty("maxLength").GetInt32(), field.Name);
                    break;
                case ChoiceField choice:
                    Assert.AreEqual("string", parameter.GetProperty("type").GetString(), field.Name);
                    CollectionAssert.AreEqual(choice.AllowedValues.ToList(), parameter.GetProperty("allowedValues").EnumerateArray().Select(value => value.GetString()).ToList(), field.Name);
                    break;
                case AddressListField addresses:
                    Assert.AreEqual("array", parameter.GetProperty("type").GetString(), field.Name);
                    Assert.IsFalse(parameter.TryGetProperty("minLength", out _), $"{field.Name} may be empty: no address is allowed then.");
                    Assert.AreEqual(addresses.MaxAddresses, parameter.GetProperty("maxLength").GetInt32(), field.Name);
                    break;
                default:
                    Assert.Fail($"{field.Name} is a field kind this test does not know.");
                    break;
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachTemplatePassesTheGateWithItsOwnAllowList(string key, int version)
    {
        var blueprint = Find(key, version);

        var result = BlueprintFiles.Gate().Check(blueprint.ReadTemplateJson(), blueprint.AllowList);

        Assert.IsEmpty(result.Findings, string.Join(", ", result.Findings));
    }

    // The gate already refuses a type the list lacks; this keeps the list from allowing one the template doesn't hold.
    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachAllowListNamesExactlyTheTypesAndApiVersionsItsTemplateUses(string key, int version)
    {
        var blueprint = Find(key, version);
        using var template = JsonDocument.Parse(blueprint.ReadTemplateJson());

        var used = template.RootElement.GetProperty("resources").EnumerateArray()
            .Select(resource => new ResourceTypeVersion(resource.GetProperty("type").GetString()!, resource.GetProperty("apiVersion").GetString()!))
            .Distinct()
            .ToList();

        CollectionAssert.AreEquivalent(used, blueprint.AllowList.Resources.ToList());
        Assert.IsEmpty(blueprint.AllowList.RoleDefinitionIds);
    }

    // Only a blueprint that names what its stack may delete deletes anything; every other one detaches (docs/06).
    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachStackDeletesOnlyWhenItsBlueprintNamesWhatItMayDelete(string key, int version)
    {
        var blueprint = Find(key, version);

        var expected = blueprint.DeletedWhenRemoved.Count == 0 ? ActionOnUnmanage.DetachAll : ActionOnUnmanage.DeleteResources;
        Assert.AreEqual(expected, blueprint.StackSettings.ActionOnUnmanage);
        foreach (var type in blueprint.DeletedWhenRemoved)
        {
            Assert.IsTrue(blueprint.AllowList.Resources.Any(resource => resource.ResourceType == type), type);
        }
    }

    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachKeptFieldIsATextFieldOtherThanTheInstance(string key, int version)
    {
        var blueprint = Find(key, version);

        foreach (var name in blueprint.KeptFields)
        {
            Assert.IsInstanceOfType<TextField>(blueprint.Fields.SingleOrDefault(field => field.Name == name), name);
            Assert.AreNotEqual(blueprint.InstanceField, name);
        }
    }

    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachAddressListIsSecuritySensitiveAndNeverTheInstance(string key, int version)
    {
        var blueprint = Find(key, version);

        foreach (var addresses in blueprint.Fields.OfType<AddressListField>())
        {
            Assert.IsTrue(addresses.IsSecuritySensitive, addresses.Name);
            Assert.AreNotEqual(blueprint.InstanceField, addresses.Name);
        }
    }

    [TestMethod]
    public void StoragePrivateFixesItsSecuritySettingsInTheTemplate()
    {
        using var template = JsonDocument.Parse(BlueprintRegistry.StoragePrivate.ReadTemplateJson());

        var account = Assert.ContainsSingle(template.RootElement.GetProperty("resources").EnumerateArray());
        var properties = account.GetProperty("properties");
        var networkAcls = properties.GetProperty("networkAcls");

        Assert.AreEqual("Microsoft.Storage/storageAccounts", account.GetProperty("type").GetString());
        Assert.AreEqual("StorageV2", account.GetProperty("kind").GetString());
        Assert.AreEqual("[resourceGroup().location]", account.GetProperty("location").GetString());
        Assert.AreEqual("Disabled", properties.GetProperty("publicNetworkAccess").GetString());
        Assert.IsFalse(properties.GetProperty("allowBlobPublicAccess").GetBoolean());
        Assert.IsFalse(properties.GetProperty("allowSharedKeyAccess").GetBoolean());
        Assert.IsTrue(properties.GetProperty("defaultToOAuthAuthentication").GetBoolean());
        Assert.AreEqual("TLS1_2", properties.GetProperty("minimumTlsVersion").GetString());
        Assert.IsTrue(properties.GetProperty("supportsHttpsTrafficOnly").GetBoolean());
        Assert.IsFalse(properties.GetProperty("allowCrossTenantReplication").GetBoolean());
        Assert.AreEqual("Deny", networkAcls.GetProperty("defaultAction").GetString());
        Assert.AreEqual("None", networkAcls.GetProperty("bypass").GetString());
        Assert.AreEqual(0, networkAcls.GetProperty("ipRules").GetArrayLength());
        Assert.AreEqual(0, networkAcls.GetProperty("virtualNetworkRules").GetArrayLength());
    }

    [TestMethod]
    public void StoragePrivateTagsComeFromPlatformData()
    {
        using var template = JsonDocument.Parse(BlueprintRegistry.StoragePrivate.ReadTemplateJson());

        var tags = Assert.ContainsSingle(template.RootElement.GetProperty("resources").EnumerateArray()).GetProperty("tags");

        Assert.AreEqual($"[parameters('{PlatformParameters.ProjectKey}')]", tags.GetProperty("project").GetString());
        Assert.AreEqual($"[parameters('{PlatformParameters.EnvironmentName}')]", tags.GetProperty("environment").GetString());
        Assert.AreEqual("devopsapp", tags.GetProperty("createdBy").GetString());
        Assert.AreEqual($"[string(parameters('{PlatformParameters.RequestId}'))]", tags.GetProperty("requestId").GetString());
        Assert.AreEqual(4, tags.EnumerateObject().Count());
    }

    [TestMethod]
    public void StoragePrivateAsksForAnAccountNameAndALocallyOrZoneRedundantSku()
    {
        var blueprint = BlueprintRegistry.StoragePrivate;

        var accountName = (TextField)blueprint.Fields.Single(field => field.Name == "accountName");
        var sku = (ChoiceField)blueprint.Fields.Single(field => field.Name == "sku");

        Assert.HasCount(2, blueprint.Fields);
        Assert.AreEqual(3, accountName.MinLength);
        Assert.AreEqual(24, accountName.MaxLength);
        Assert.AreEqual("abcdefghijklmnopqrstuvwxyz0123456789", accountName.AllowedCharacters);
        CollectionAssert.AreEqual(new List<string> { "Standard_LRS", "Standard_ZRS" }, sku.AllowedValues.ToList());
        Assert.IsFalse(accountName.IsSecuritySensitive);
        Assert.IsFalse(sku.IsSecuritySensitive);
        Assert.IsTrue(blueprint.AllowsEnvironment(EnvironmentKind.Prod));
        Assert.AreSame(blueprint, BlueprintRegistry.Find("storage-private", 1));
        Assert.IsNull(BlueprintRegistry.Find("storage-private", 2));
        Assert.IsNull(BlueprintRegistry.Find("Storage-Private", 1));
    }

    // The instance name ends up in the stack name, which reaches the deployment script.
    [TestMethod]
    [DynamicData(nameof(Blueprints))]
    public void EachInstanceFieldIsATextFieldWhoseEveryValueIsAStackNameSegment(string key, int version)
    {
        var blueprint = Find(key, version);

        var field = blueprint.Fields.SingleOrDefault(field => field.Name == blueprint.InstanceField);

        var text = Assert.IsInstanceOfType<TextField>(field, $"{key} v{version} names no text field as its instance.");
        Assert.IsTrue(text.AllowedCharacters.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'), text.AllowedCharacters);
    }

    [TestMethod]
    public void TheRegistryBicepVersionIsThePinnedOne()
    {
        Assert.AreEqual(BlueprintRegistry.BicepVersion, BlueprintFiles.PinnedBicepVersion);
    }

    private static Blueprint Find(string key, int version) =>
        BlueprintRegistry.Find(key, version) ?? throw new InvalidOperationException($"{key} v{version} is not registered.");

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}
