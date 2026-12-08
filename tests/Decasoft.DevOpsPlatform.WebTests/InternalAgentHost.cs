namespace Decasoft.DevOpsPlatform.WebTests;

// The settings and tokens of the Internal Agent API's Layer 1, as Entra would issue them for the test tenant.
internal static class InternalAgentHost
{
    public const string ClientId = "3b0f6c1e-2d4a-4b8e-9c7d-5e6f7a8b9c0d";
    public const string AgentsObjectId = "7c2d9e4f-1a3b-4c5d-8e6f-9a0b1c2d3e4f";
    public const string DevelopmentClientId = "4d1e7f2a-3b5c-4d6e-8f9a-0b1c2d3e4f5a";
    public const string DevelopmentCallerObjectId = "8e3f0a5b-2c4d-4e6f-9a0b-1c2d3e4f5a6b";
    public const string AzureCliClientId = "04b07795-8ddb-461a-bbee-02f9e1bf7b46";
    public const string OtherTenantId = "72f988bf-86f1-41af-91ab-2d7cd011db47";
    public const string PingPath = "/internal/v1/agent/ping";
    public const string PolicyName = "InternalAgentCaller";

    public static string Issuer => WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0";

    public static Dictionary<string, string> ProductionSettings() => new()
    {
        ["InternalAgent:TenantId"] = WebHostFactory.TenantId,
        ["InternalAgent:ClientId"] = ClientId,
        ["InternalAgent:AgentsObjectId"] = AgentsObjectId,
    };

    public static Dictionary<string, string> DevelopmentSettings() => new()
    {
        ["InternalAgent:TenantId"] = WebHostFactory.TenantId,
        ["InternalAgent:ClientId"] = ClientId,
        ["InternalAgent:DevelopmentClientId"] = DevelopmentClientId,
        ["InternalAgent:DevelopmentCallerObjectIds:0"] = DevelopmentCallerObjectId,
    };

    /// <summary>What Entra puts in a v2.0 app-only token for the Agents host's managed identity.</summary>
    public static Dictionary<string, object> AppClaims() => new()
    {
        ["ver"] = "2.0",
        ["tid"] = WebHostFactory.TenantId,
        ["oid"] = AgentsObjectId,
        ["sub"] = AgentsObjectId,
        ["azp"] = "1e2f3a4b-5c6d-4e7f-8a9b-0c1d2e3f4a5b",
        ["azpacr"] = "2",
        ["idtyp"] = "app",
        ["roles"] = new[] { "Agents.CatalogCaller" },
    };

    /// <summary>What Entra puts in a v2.0 delegated token Azure CLI gets for the development registration; no idtyp by default.</summary>
    public static Dictionary<string, object> DeveloperClaims() => new()
    {
        ["ver"] = "2.0",
        ["tid"] = WebHostFactory.TenantId,
        ["oid"] = DevelopmentCallerObjectId,
        ["sub"] = "developer-subject",
        ["azp"] = AzureCliClientId,
        ["azpacr"] = "0",
        ["scp"] = "Agents.DevCaller",
        ["name"] = "Developer",
    };
}
