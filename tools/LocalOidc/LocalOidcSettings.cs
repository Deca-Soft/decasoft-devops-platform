namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

internal sealed record LocalOidcSettings(string TenantId, string ClientId)
{
    public const string SectionName = "LocalOidc";

    public static LocalOidcSettings Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        return new LocalOidcSettings(ReadGuid(section, "TenantId"), ReadGuid(section, "ClientId"));
    }

    private static string ReadGuid(IConfigurationSection section, string key) =>
        Guid.TryParse(section[key], out var value) && value != Guid.Empty
            ? value.ToString("D")
            : throw new InvalidOperationException($"{SectionName}:{key} must be the GUID the web app has in AzureAd:{key}.");
}
