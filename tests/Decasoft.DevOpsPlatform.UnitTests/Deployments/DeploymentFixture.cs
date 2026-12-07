using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

internal static class DeploymentFixture
{
    public const string AccountName = "stbilling01";
    public const string ProjectKey = "billing";
    public const int EnvironmentId = 7;
    public const string EnvironmentName = "dev";
    public const int RequestId = 42;

    public static readonly Guid Subscription = Guid.Parse("0b1f6c2e-5a7d-4e8f-9c3b-2d4a6e8f0a1c");

    public static readonly Guid Principal = Guid.Parse("7d3e9a10-4b2c-4f6e-8a1d-5c7b9e2f4a60");

    public static ResourceGroupScope Scope { get; } = ResourceGroupScope.Create(Subscription, "rg-billing-dev");

    public static Dictionary<string, string?> Values(string accountName = AccountName, string sku = "Standard_LRS") => new()
    {
        ["accountName"] = accountName,
        ["sku"] = sku,
    };

    public static DeploymentInputs Inputs(
        IReadOnlyDictionary<string, string?>? values = null,
        string projectKey = ProjectKey,
        string environmentName = EnvironmentName,
        int requestId = RequestId,
        int environmentId = EnvironmentId) =>
        new(BlueprintRegistry.StoragePrivate.Key, BlueprintRegistry.StoragePrivate.Version, projectKey, environmentId, environmentName, requestId, values ?? Values());

    public static PreparedDeployment Prepare(
        IReadOnlyDictionary<string, string?>? values = null,
        string projectKey = ProjectKey,
        string environmentName = EnvironmentName,
        int environmentId = EnvironmentId) =>
        PreparedDeployment.Prepare(BlueprintFiles.Gate(), Inputs(values, projectKey, environmentName, environmentId: environmentId));

    public static DeploymentScriptGenerator Generator(ISecretScanner? secrets = null) =>
        new(secrets ?? new SecretScanner(CanarySet.None, new FakeTimeProvider()));

    public static GeneratedDeployment Generate(PreparedDeployment? prepared = null, ResourceGroupScope? scope = null, StackSettings? settings = null) =>
        Generator().Generate(prepared ?? Prepare(), scope ?? Scope, settings ?? StackSettings.Default);

    public static bool SameJson(string expected, string actual)
    {
        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        return JsonElement.DeepEquals(left.RootElement, right.RootElement);
    }
}

/// <summary>Scans as a real scanner would, but reports one hit in every JSON document: proves the caller acts on a hit.</summary>
internal sealed class SecretEverywhere : ISecretScanner
{
    public SecretScan Scan(string text) => new([new SecretHit(SecretKind.KeywordToken, 0, text.Length)]);

    public JsonSecretScan ScanJson(JsonElement json) => new([new JsonSecretHit(0, false, SecretKind.KeywordToken, 0, 1)]);
}
