using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class InternalAgentConfigurationTests
{
    [TestMethod]
    [DataRow("Production", "InternalAgent:DevelopmentClientId")]
    [DataRow("Production", "InternalAgent:DevelopmentCallerObjectIds")]
    [DataRow("Staging", "InternalAgent:DevelopmentClientId")]
    [DataRow("Staging", "InternalAgent:DevelopmentCallerObjectIds")]
    [DataRow("Testing", "InternalAgent:DevelopmentClientId")]
    [DataRow("Testing", "InternalAgent:DevelopmentCallerObjectIds")]
    public void OutsideDevelopmentTheHostRefusesADevelopmentCallerSetting(string environment, string key)
    {
        var settings = InternalAgentHost.ProductionSettings();
        AddDevelopmentSetting(settings, key);
        using var factory = new WebHostFactory(environment, settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
    }

    // The development settings alone, without the switch that turns the API on, still say this is not a developer's machine.
    [TestMethod]
    [DataRow("InternalAgent:DevelopmentClientId")]
    [DataRow("InternalAgent:DevelopmentCallerObjectIds")]
    public void InProductionTheHostRefusesADevelopmentCallerSettingEvenWithTheApiOff(string key)
    {
        var settings = new Dictionary<string, string>();
        AddDevelopmentSetting(settings, key);
        using var factory = new WebHostFactory("Production", settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
    }

    [TestMethod]
    [DataRow("InternalAgent:DevelopmentClientId")]
    [DataRow("InternalAgent:DevelopmentCallerObjectIds")]
    public void OnAppServiceTheHostRefusesADevelopmentCallerSettingEvenInDevelopment(string key)
    {
        var settings = InternalAgentHost.DevelopmentSettings();
        settings.Remove("InternalAgent:DevelopmentClientId");
        settings.Remove("InternalAgent:DevelopmentCallerObjectIds:0");
        AddDevelopmentSetting(settings, key);
        settings["WEBSITE_SITE_NAME"] = "devopsapp-dev-web";
        using var factory = new WebHostFactory("Development", settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
        Assert.Contains("WEBSITE_SITE_NAME", exception.Message);
    }

    [TestMethod]
    [DataRow("Production", "InternalAgent:TenantId", InternalAgentHost.OtherTenantId)]
    [DataRow("Production", "InternalAgent:TenantId", null)]
    [DataRow("Production", "InternalAgent:TenantId", "common")]
    [DataRow("Production", "InternalAgent:ClientId", "api://" + InternalAgentHost.ClientId)]
    [DataRow("Production", "InternalAgent:ClientId", "00000000-0000-0000-0000-000000000000")]
    [DataRow("Production", "InternalAgent:AgentsObjectId", null)]
    [DataRow("Production", "InternalAgent:AgentsObjectId", "not-a-guid")]
    [DataRow("Development", "InternalAgent:DevelopmentCallerObjectIds:0", null)]
    [DataRow("Development", "InternalAgent:DevelopmentCallerObjectIds:0", "not-a-guid")]
    [DataRow("Development", "InternalAgent:DevelopmentClientId", "api://" + InternalAgentHost.DevelopmentClientId)]
    [DataRow("Development", "InternalAgent:ClientId", null)]
    public void TheHostRefusesAnInvalidInternalAgentSetting(string environment, string key, string? value)
    {
        var settings = environment == "Development" ? InternalAgentHost.DevelopmentSettings() : InternalAgentHost.ProductionSettings();
        if (value is null)
        {
            settings.Remove(key);
        }
        else
        {
            settings[key] = value;
        }

        using var factory = new WebHostFactory(environment, settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key.Replace(":0", string.Empty, StringComparison.Ordinal), exception.Message);
    }

    [TestMethod]
    [DataRow("the app ID URI as audience", "ValidAudience")]
    [DataRow("another audience", "ValidAudience")]
    [DataRow("a second audience", "ValidAudiences")]
    [DataRow("the app ID URI in Audience", "Audience")]
    [DataRow("the tenant's v1 issuer", "ValidIssuer")]
    [DataRow("a second issuer", "ValidIssuers")]
    [DataRow("an issuer validator", "IssuerValidator")]
    [DataRow("an issuer validator using configuration", "IssuerValidatorUsingConfiguration")]
    [DataRow("a static configuration", "Configuration")]
    [DataRow("a static configuration manager", "ConfigurationManager")]
    [DataRow("a configuration manager for another tenant", "ConfigurationManager")]
    [DataRow("another configuration manager for the token checks", "ConfigurationManager")]
    [DataRow("another authority", "Authority")]
    [DataRow("another metadata address", "MetadataAddress")]
    [DataRow("a signing key", "IssuerSigningKey")]
    [DataRow("signing keys", "IssuerSigningKeys")]
    [DataRow("a key resolver", "IssuerSigningKeyResolver")]
    [DataRow("a key resolver using configuration", "IssuerSigningKeyResolverUsingConfiguration")]
    [DataRow("a signature validator", "SignatureValidator")]
    [DataRow("an audience validator", "AudienceValidator")]
    [DataRow("a lifetime validator", "LifetimeValidator")]
    [DataRow("issuer check off", "ValidateIssuer")]
    [DataRow("audience check off", "ValidateAudience")]
    [DataRow("lifetime check off", "ValidateLifetime")]
    [DataRow("unsigned tokens", "RequireSignedTokens")]
    [DataRow("a longer clock skew", "ClockSkew")]
    [DataRow("metadata over http", "RequireHttpsMetadata")]
    [DataRow("claims mapped", "MapInboundClaims")]
    [DataRow("another role claim", "RoleClaimType")]
    [DataRow("error details", "IncludeErrorDetails")]
    [DataRow("another token handler", "TokenHandlers")]
    [DataRow("the legacy token validators", "UseSecurityTokenValidators")]
    public void TheHostRefusesInternalAgentHandlerOptionsThatWidenTheTokenChecks(string route, string expected)
    {
        using var factory = new WebHostFactory("Production", settings: InternalAgentHost.ProductionSettings(), configureServices: services =>
            services.PostConfigure<JwtBearerOptions>(WebHostFactory.InternalAgentScheme, options => Weaken(options, route)));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Development")]
    public void TheHostStartsWithTheInternalAgentSettings(string environment)
    {
        using var factory = new WebHostFactory(
            environment, settings: environment == "Development" ? InternalAgentHost.DevelopmentSettings() : InternalAgentHost.ProductionSettings());

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    private static void AddDevelopmentSetting(Dictionary<string, string> settings, string key)
    {
        if (key == "InternalAgent:DevelopmentClientId")
        {
            settings[key] = InternalAgentHost.DevelopmentClientId;
        }
        else
        {
            settings[key + ":0"] = InternalAgentHost.DevelopmentCallerObjectId;
        }
    }

    private static void Weaken(JwtBearerOptions options, string route)
    {
        var parameters = options.TokenValidationParameters;
        var authority = WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0";
        switch (route)
        {
            case "the app ID URI as audience":
                parameters.ValidAudience = "api://" + InternalAgentHost.ClientId;
                break;
            case "another audience":
                parameters.ValidAudience = InternalAgentHost.DevelopmentClientId;
                break;
            case "a second audience":
                parameters.ValidAudiences = [InternalAgentHost.ClientId, "api://" + InternalAgentHost.ClientId];
                break;
            case "the app ID URI in Audience":
                options.Audience = "api://" + InternalAgentHost.ClientId;
                break;
            case "the tenant's v1 issuer":
                parameters.ValidIssuer = "https://sts.windows.net/" + WebHostFactory.TenantId + "/";
                break;
            case "a second issuer":
                parameters.ValidIssuers = ["https://sts.windows.net/" + WebHostFactory.TenantId + "/"];
                break;
            case "an issuer validator":
                parameters.IssuerValidator = (issuer, _, _) => issuer;
                break;
            case "an issuer validator using configuration":
                parameters.IssuerValidatorUsingConfiguration = (issuer, _, _, _) => issuer;
                break;
            case "a static configuration":
                options.Configuration = new OpenIdConnectConfiguration { Issuer = "https://sts.windows.net/" + WebHostFactory.TenantId + "/" };
                break;
            case "a static configuration manager":
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration());
                break;
            case "a configuration manager for another tenant":
                options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    WebHostFactory.LoginHost + InternalAgentHost.OtherTenantId + "/v2.0/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever());
                break;
            case "another configuration manager for the token checks":
                parameters.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    authority + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever());
                break;
            case "another authority":
                options.Authority = WebHostFactory.LoginHost + "common/v2.0";
                break;
            case "another metadata address":
                options.MetadataAddress = "https://evil.example.invalid/.well-known/openid-configuration";
                break;
            case "a signing key":
                parameters.IssuerSigningKey = new SymmetricSecurityKey(new byte[32]);
                break;
            case "signing keys":
                parameters.IssuerSigningKeys = [new SymmetricSecurityKey(new byte[32])];
                break;
            case "a key resolver":
                parameters.IssuerSigningKeyResolver = (_, _, _, _) => [];
                break;
            case "a key resolver using configuration":
                parameters.IssuerSigningKeyResolverUsingConfiguration = (_, _, _, _, _) => [];
                break;
            case "a signature validator":
                parameters.SignatureValidator = (token, _) => new JsonWebToken(token);
                break;
            case "an audience validator":
                parameters.AudienceValidator = (_, _, _) => true;
                break;
            case "a lifetime validator":
                parameters.LifetimeValidator = (_, _, _, _) => true;
                break;
            case "issuer check off":
                parameters.ValidateIssuer = false;
                break;
            case "audience check off":
                parameters.ValidateAudience = false;
                break;
            case "lifetime check off":
                parameters.ValidateLifetime = false;
                break;
            case "unsigned tokens":
                parameters.RequireSignedTokens = false;
                break;
            case "a longer clock skew":
                parameters.ClockSkew = TimeSpan.FromHours(1);
                break;
            case "metadata over http":
                options.RequireHttpsMetadata = false;
                break;
            case "claims mapped":
                options.MapInboundClaims = true;
                break;
            case "another role claim":
                parameters.RoleClaimType = "http://schemas.microsoft.com/ws/2008/06/identity/claims/role";
                break;
            case "error details":
                options.IncludeErrorDetails = true;
                break;
            case "another token handler":
                options.TokenHandlers.Add(new JsonWebTokenHandler());
                break;
            default:
                options.UseSecurityTokenValidators = true;
                break;
        }
    }
}
