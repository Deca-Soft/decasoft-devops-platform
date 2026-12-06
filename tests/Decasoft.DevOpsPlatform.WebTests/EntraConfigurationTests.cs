using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.Configuration;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Validators;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class EntraConfigurationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task WithOnlyTheCommittedDevelopmentSettingsSignInGoesToMicrosoft()
    {
        await using var factory = new WebHostFactory("Development", editAzureAd: settings => settings.Clear());
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            response.Headers.Location!.AbsoluteUri);
    }

    [TestMethod]
    public void TheHostRefusesToStartWithoutEntraConfiguration()
    {
        using var factory = new WebHostFactory(editAzureAd: settings => settings.Clear());

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd", exception.Message);
    }

    [TestMethod]
    [DataRow("AzureAd:TenantId", "common")]
    [DataRow("AzureAd:TenantId", "organizations")]
    [DataRow("AzureAd:TenantId", "consumers")]
    [DataRow("AzureAd:TenantId", "not-a-guid")]
    [DataRow("AzureAd:TenantId", "00000000-0000-0000-0000-000000000000")]
    [DataRow("AzureAd:ClientId", "not-a-guid")]
    [DataRow("AzureAd:Instance", "http://login.microsoftonline.com/")]
    [DataRow("AzureAd:Instance", "login.microsoftonline.com")]
    public void TheHostRefusesToStartWithAnInvalidEntraSetting(string key, string value)
    {
        using var factory = new WebHostFactory(editAzureAd: settings => settings[key] = value);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
    }

    [TestMethod]
    [DataRow("AzureAd:TenantId")]
    [DataRow("AzureAd:ClientId")]
    [DataRow("AzureAd:Instance")]
    public void TheHostRefusesToStartWithoutAnEntraSetting(string key)
    {
        using var factory = new WebHostFactory(editAzureAd: settings => settings.Remove(key));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
    }

    [TestMethod]
    [DataRow("Production", "https://localhost:7190/")]
    [DataRow("Staging", "https://localhost:7190/")]
    [DataRow("Testing", "https://127.0.0.1:7190/")]
    [DataRow("Development", "https://localhost:7190/")]
    [DataRow("Development", "https://sign-in.example.invalid/")]
    [DataRow("Production", "https://login.microsoftonline.com.example.invalid/")]
    [DataRow("Production", "https://login.microsoftonline.com:8443/")]
    [DataRow("Production", "https://login.microsoftonline.com/other/")]
    public void TheHostRefusesASignInInstanceOtherThanMicrosoft(string environment, string instance)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => settings["AzureAd:Instance"] = instance);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Instance", exception.Message);
    }

    [TestMethod]
    [DataRow("Production", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Staging", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Testing", "https://127.0.0.1:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Production", "https://login.microsoftonline.com.example.invalid/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Production", "https://login.microsoftonline.com:8443/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Production", "http://login.microsoftonline.com/" + WebHostFactory.TenantId + "/v2.0")]
    public void OutsideDevelopmentTheHostRefusesAnAuthorityOtherThanMicrosoft(string environment, string authority)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => UseAuthorityAlone(settings, authority));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("https://sign-in.example.invalid/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("https://localhost.example.invalid/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("https://10.0.0.5:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("http://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    public void InDevelopmentTheHostRefusesAnAuthorityThatIsNeitherMicrosoftNorLocal(string authority)
    {
        using var factory = new WebHostFactory("Development", editAzureAd: settings => UseAuthorityAlone(settings, authority));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("Development", WebHostFactory.LoginHost + "organizations/v2.0")]
    [DataRow("Development", WebHostFactory.LoginHost + "common/v2.0")]
    [DataRow("Development", "https://localhost:7190/" + WebHostFactory.TenantId)]
    [DataRow("Development", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0?p=other")]
    [DataRow("Development", WebHostFactory.LoginHost + "00000000-0000-0000-0000-000000000000/v2.0")]
    [DataRow("Development", "https://localhost:7190//" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Development", "https://localhost:7190/x/../" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Development", "https://localhost:7190/%2e/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Development", " https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Development", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0//")]
    [DataRow("Development", "https://localhost:7190/11111111222233334444555555555555/v2.0")]
    [DataRow("Development", "https://localhost:7190/{11111111-2222-3333-4444-555555555555}/v2.0")]
    public void TheHostRefusesAnAuthorityThatIsNotOneTenantsV2Endpoint(string environment, string authority)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => UseAuthorityAlone(settings, authority));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("Production", WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Development", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    public void TheHostRefusesAnAuthorityNextToAnInstanceAndTenant(string environment, string authority)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => settings["AzureAd:Authority"] = authority);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("https://127.0.0.1:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0/")]
    public void InDevelopmentTheHostStartsWithALocalAuthority(string authority)
    {
        using var factory = new WebHostFactory("Development", editAzureAd: settings => UseAuthorityAlone(settings, authority));

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Staging")]
    [DataRow("Testing")]
    public void OutsideDevelopmentTheHostRefusesAnAuthorityEvenOnMicrosoft(string environment)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings =>
            UseAuthorityAlone(settings, WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0"));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("Production", "MetadataAddress", "https://evil.example.invalid/meta", "MetadataAddress")]
    [DataRow("Production", "MetadataAddress", WebHostFactory.LoginHost + "common/v2.0/.well-known/openid-configuration", "MetadataAddress")]
    [DataRow("Development", "MetadataAddress", "https://evil.example.invalid/meta", "MetadataAddress")]
    [DataRow("Production", "TokenValidationParameters:ValidateIssuer", "false", "ValidateIssuer")]
    [DataRow("Production", "TokenValidationParameters:RequireSignedTokens", "false", "RequireSignedTokens")]
    [DataRow("Production", "TokenValidationParameters:ValidateAudience", "false", "ValidateAudience")]
    [DataRow("Production", "TokenValidationParameters:ValidateLifetime", "false", "ValidateLifetime")]
    [DataRow("Production", "TokenValidationParameters:ClockSkew", "00:05:01", "ClockSkew")]
    [DataRow("Production", "TokenValidationParameters:ClockSkew", "1.00:00:00", "ClockSkew")]
    [DataRow("Testing", "TokenValidationParameters:ClockSkew", "1.00:00:00", "ClockSkew")]
    [DataRow("Production", "TokenValidationParameters:RequireExpirationTime", "false", "RequireExpirationTime")]
    [DataRow("Production", "TokenValidationParameters:RequireAudience", "false", "RequireAudience")]
    [DataRow("Production", "TokenValidationParameters:ValidAudience", "00000003-0000-0000-c000-000000000000", "ValidAudience")]
    [DataRow("Production", "TokenValidationParameters:ValidAudience", "api://" + WebHostFactory.ClientId, "ValidAudience")]
    [DataRow("Production", "TokenValidationParameters:ValidAudiences:0", "00000003-0000-0000-c000-000000000000", "ValidAudiences")]
    [DataRow("Testing", "TokenValidationParameters:ValidAudiences:0", "00000003-0000-0000-c000-000000000000", "ValidAudiences")]
    [DataRow("Production", "TokenValidationParameters:ValidIssuer", WebHostFactory.LoginHost + "72f988bf-86f1-41af-91ab-2d7cd011db47/v2.0", "ValidIssuer")]
    [DataRow("Production", "TokenValidationParameters:ValidIssuers:0", "https://sts.windows.net/" + WebHostFactory.TenantId + "/", "ValidIssuers")]
    [DataRow("Development", "TokenValidationParameters:ValidIssuers:0", "https://evil.example.invalid/", "ValidIssuers")]
    public void TheHostRefusesASignInSettingThatWeakensTheOpenIdConnectHandler(string environment, string key, string value, string expected)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => settings["AzureAd:" + key] = value);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(expected, exception.Message);
    }

    [TestMethod]
    [DataRow(null, null)]
    [DataRow("TokenValidationParameters:ClockSkew", "00:05:00")]
    [DataRow("TokenValidationParameters:ValidAudience", WebHostFactory.ClientId)]
    [DataRow("TokenValidationParameters:ValidAudiences:0", WebHostFactory.ClientId)]
    [DataRow("TokenValidationParameters:ValidIssuer", WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0")]
    public async Task InProductionTheHostStartsWithTokenChecksThatNameOnlyItsOwnTenantAndClient(string? key, string? value)
    {
        await using var factory = new WebHostFactory("Production", editAzureAd: settings =>
        {
            if (key is not null)
            {
                settings["AzureAd:" + key] = value!;
            }
        });
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?", response.Headers.Location!.AbsoluteUri);
    }

    // What the local-Entra test hosts do: the issuer pinned to the tenant's own v2.0 issuer is no wider than the default.
    [TestMethod]
    public void InProductionTheHostStartsWithTheIssuerPinnedToItsOwnTenant()
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.TokenValidationParameters.IssuerValidator = null;
                options.TokenValidationParameters.ValidIssuer = LocalEntra.Issuer;
            }));

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    // What a host started in parallel with another host of the same authority holds: an Entra issuer validator that
    // IdentityModel's process-wide cache no longer returns.
    [TestMethod]
    public void InProductionTheHostStartsWithAnEntraIssuerValidatorForItsAuthorityThatTheCacheNoLongerHolds()
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                var notCached = (AadIssuerValidator)Activator.CreateInstance(
                    typeof(AadIssuerValidator), BindingFlags.Instance | BindingFlags.NonPublic, binder: null, [null, options.Authority], culture: null)!;
                Assert.AreNotSame(AadIssuerValidator.GetAadIssuerValidator(options.Authority!), notCached);
                options.TokenValidationParameters.IssuerValidator = notCached.Validate;
            }));

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    // Configuration does not reach these today (Microsoft.Identity.Web overwrites or does not bind them); they can still
    // come from a later Microsoft.Identity.Web version or a Configure call in code.
    [TestMethod]
    [DataRow("ResponseType")]
    [DataRow("RequireNonce")]
    [DataRow("RequireState")]
    [DataRow("ProtocolValidator")]
    [DataRow("OnTokenValidated")]
    [DataRow("Events")]
    [DataRow("EventsType")]
    [DataRow("RequireHttpsMetadata")]
    [DataRow("Configuration")]
    [DataRow("IssuerValidator")]
    [DataRow("IssuerValidatorUsingConfiguration")]
    [DataRow("AudienceValidator")]
    [DataRow("LifetimeValidator")]
    [DataRow("SignatureValidator")]
    [DataRow("SignatureValidatorUsingConfiguration")]
    [DataRow("IssuerSigningKey")]
    [DataRow("IssuerSigningKeys")]
    [DataRow("IssuerSigningKeyResolver")]
    [DataRow("IssuerSigningKeyResolverUsingConfiguration")]
    [DataRow("TypeValidator")]
    [DataRow("AlgorithmValidator")]
    [DataRow("TransformBeforeSignatureValidation")]
    [DataRow("TokenReader")]
    public void TheHostRefusesHandlerOptionsWeakenedOutsideConfiguration(string setting)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                var parameters = options.TokenValidationParameters;
                switch (setting)
                {
                    case "TypeValidator":
                        parameters.TypeValidator = (type, _, _) => type;
                        break;
                    case "AlgorithmValidator":
                        parameters.AlgorithmValidator = (_, _, _, _) => true;
                        break;
                    case "TransformBeforeSignatureValidation":
                        parameters.TransformBeforeSignatureValidation = (token, _) => token;
                        break;
                    case "TokenReader":
                        parameters.TokenReader = (token, _) => new JsonWebToken(token);
                        break;
                    case "IssuerValidator":
                        parameters.IssuerValidator = (issuer, _, _) => issuer;
                        break;
                    case "IssuerValidatorUsingConfiguration":
                        parameters.IssuerValidatorUsingConfiguration = (issuer, _, _, _) => issuer;
                        break;
                    case "AudienceValidator":
                        parameters.AudienceValidator = (_, _, _) => true;
                        break;
                    case "LifetimeValidator":
                        parameters.LifetimeValidator = (_, _, _, _) => true;
                        break;
                    case "SignatureValidator":
                        parameters.SignatureValidator = (token, _) => new JsonWebToken(token);
                        break;
                    case "SignatureValidatorUsingConfiguration":
                        parameters.SignatureValidatorUsingConfiguration = (token, _, _) => new JsonWebToken(token);
                        break;
                    case "IssuerSigningKey":
                        parameters.IssuerSigningKey = new SymmetricSecurityKey(new byte[32]);
                        break;
                    case "IssuerSigningKeys":
                        parameters.IssuerSigningKeys = [new SymmetricSecurityKey(new byte[32])];
                        break;
                    case "IssuerSigningKeyResolver":
                        parameters.IssuerSigningKeyResolver = (_, _, _, _) => [];
                        break;
                    case "IssuerSigningKeyResolverUsingConfiguration":
                        parameters.IssuerSigningKeyResolverUsingConfiguration = (_, _, _, _, _) => [];
                        break;
                    case "ResponseType":
                        options.ResponseType = "id_token";
                        break;
                    case "RequireNonce":
                        options.ProtocolValidator.RequireNonce = false;
                        break;
                    case "RequireState":
                        options.ProtocolValidator.RequireState = false;
                        break;
                    case "ProtocolValidator":
                        options.ProtocolValidator = new NonceIgnoringValidator();
                        break;
                    case "OnTokenValidated":
                        var nonceChecked = options.Events.OnTokenValidated;
                        options.Events.OnTokenValidated = context => nonceChecked(context);
                        break;
                    case "Events":
                        options.Events = new TokenValidatedSkippingEvents { OnTokenValidated = options.Events.OnTokenValidated };
                        break;
                    case "EventsType":
                        options.EventsType = typeof(OpenIdConnectEvents);
                        break;
                    case "RequireHttpsMetadata":
                        options.RequireHttpsMetadata = false;
                        break;
                    default:
                        options.Configuration = new OpenIdConnectConfiguration { AuthorizationEndpoint = "https://evil.example.invalid/authorize" };
                        break;
                }
            }));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(setting, exception.Message);
    }

    [TestMethod]
    public void TheHostRefusesATokenValidatedHandlerAddedBeforeTheNonceCheck()
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                Func<TokenValidatedContext, Task> runsFirst = _ => Task.CompletedTask;
                options.Events.OnTokenValidated = runsFirst + options.Events.OnTokenValidated;
            }));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("OnTokenValidated", exception.Message);
    }

    [TestMethod]
    [DataRow("code id_token")]
    [DataRow("code token")]
    [DataRow("id_token code")]
    public void TheHostRefusesAResponseTypeOtherThanCodeAlone(string responseType)
    {
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                options.ResponseType = responseType));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("ResponseType", exception.Message);
    }

    [TestMethod]
    [DataRow("an authority for every work account", "Authority")]
    [DataRow("metadata read from the common endpoint", "ConfigurationManager")]
    [DataRow("metadata handed over in code", "ConfigurationManager")]
    [DataRow("metadata handed over by an event handler", "ConfigurationManager")]
    [DataRow("an Entra issuer validator for every tenant", "IssuerValidator")]
    [DataRow("a static issuer of another tenant", "Configuration")]
    public void TheHostRefusesHandlerOptionsThatTrustAnotherTenant(string route, string expected)
    {
        const string Common = WebHostFactory.LoginHost + "common/v2.0";
        using var factory = new WebHostFactory("Production", configureServices: services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                switch (route)
                {
                    case "an authority for every work account":
                        options.Authority = WebHostFactory.LoginHost + "organizations/v2.0";
                        break;
                    case "metadata read from the common endpoint":
                        options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                            Common + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever());
                        break;
                    case "metadata handed over in code":
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration { Issuer = Common });
                        break;
                    case "metadata handed over by an event handler":
                        ((ConfigurationManager<OpenIdConnectConfiguration>)options.ConfigurationManager!).ConfigurationEventHandler =
                            new HandOverConfiguration(new OpenIdConnectConfiguration { Issuer = Common });
                        break;
                    case "an Entra issuer validator for every tenant":
                        options.TokenValidationParameters.IssuerValidator = AadIssuerValidator.GetAadIssuerValidator(Common).Validate;
                        break;
                    default:
                        options.Configuration = new OpenIdConnectConfiguration { Issuer = WebHostFactory.LoginHost + "72f988bf-86f1-41af-91ab-2d7cd011db47/v2.0" };
                        break;
                }
            }));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient(), route);

        Assert.Contains(expected, exception.Message, route);
    }

    // Microsoft.Identity.Web builds a B2C authority from Domain and the policy, and the TenantId check no longer applies.
    [TestMethod]
    [DataRow("AzureAd:SignUpSignInPolicyId")]
    [DataRow("AzureAd:ResetPasswordPolicyId")]
    [DataRow("AzureAd:EditProfilePolicyId")]
    public void TheHostRefusesAB2CPolicy(string key)
    {
        using var factory = new WebHostFactory("Production", editAzureAd: settings =>
        {
            settings["AzureAd:Domain"] = "organizations";
            settings[key] = "B2C_1_signin";
        });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
    }

    [TestMethod]
    public void TheHostRefusesToStartWithoutAClientCredential()
    {
        using var factory = new WebHostFactory(editAzureAd: settings =>
        {
            foreach (var key in settings.Keys.Where(key => key.StartsWith("AzureAd:ClientCredentials:", StringComparison.Ordinal)).ToArray())
            {
                settings.Remove(key);
            }
        });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:ClientCredentials", exception.Message);
    }

    // Empty, not removed: in Development appsettings.Development.json would fill them back in.
    private static void UseAuthorityAlone(IDictionary<string, string> settings, string authority)
    {
        settings["AzureAd:Instance"] = string.Empty;
        settings["AzureAd:TenantId"] = string.Empty;
        settings["AzureAd:Authority"] = authority;
    }

    private sealed class HandOverConfiguration(OpenIdConnectConfiguration handedOver) : IConfigurationEventHandler<OpenIdConnectConfiguration>
    {
        public Task<ConfigurationEventHandlerResult<OpenIdConnectConfiguration>> BeforeRetrieveAsync(string metadataAddress, CancellationToken cancellationToken) =>
            Task.FromResult(new ConfigurationEventHandlerResult<OpenIdConnectConfiguration>(handedOver, DateTimeOffset.UnixEpoch));

        public Task AfterUpdateAsync(string metadataAddress, OpenIdConnectConfiguration configuration, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NonceIgnoringValidator : OpenIdConnectProtocolValidator
    {
        protected override void ValidateNonce(OpenIdConnectProtocolValidationContext validationContext)
        {
        }
    }

    private sealed class TokenValidatedSkippingEvents : OpenIdConnectEvents
    {
        public override Task TokenValidated(TokenValidatedContext context) => Task.CompletedTask;
    }
}
