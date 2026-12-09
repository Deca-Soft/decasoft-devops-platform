namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

/// <param name="OmitAuthTime">Leaves <c>auth_time</c> out of the ID token, as Entra ID does until the registration asks for it.</param>
internal sealed record LocalOidcSettings(string TenantId, string ClientId, bool OmitAuthTime = false)
{
    public const string SectionName = "LocalOidc";

    public static LocalOidcSettings Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        return new LocalOidcSettings(ReadGuid(section, "TenantId"), ReadGuid(section, "ClientId"), section.GetValue<bool>("OmitAuthTime"));
    }

    private static string ReadGuid(IConfigurationSection section, string key) =>
        Guid.TryParse(section[key], out var value) && value != Guid.Empty
            ? value.ToString("D")
            : throw new InvalidOperationException($"{SectionName}:{key} must be the GUID the web app has in AzureAd:{key}.");
}
