using System.Net;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

// The real callback and Program.cs; the sink receives every line the Logging filters in appsettings.json let through.
[TestClass]
public sealed class AccessLogTests
{
    private const string SignInFailedPath = "/sign-in-failed";
    private const string EntraDescription = "AADSTS50105: The signed in user 'someone@example.invalid' is not assigned to a role for the application.";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnAccountWithoutAnAppRoleOpeningAPageLeavesOneWarningWithTheRouteAndTheFailedRequirement()
    {
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = [], Name = "No Role User" };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);

        using var page = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual("/access-denied", page.Headers.Location?.AbsolutePath);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("RequestForbidden", warning.EventName);
        Assert.Contains("Route=/inventory", warning.Values);
        Assert.Contains("FailedRequirements=RolesAuthorizationRequirement", warning.Values);
        AssertNothingPersonal(log.Lines, entra);
    }

    [TestMethod]
    public async Task AnAccountWithAnAppRoleOpeningAPageLeavesNoWarning()
    {
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);

        using var page = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        Assert.IsEmpty(log.WarningsFromTheApp);
    }

    // Every sign-in starts with this challenge, so it is not a denial.
    [TestMethod]
    public async Task AnAnonymousRequestIsChallengedWithoutAWarning()
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();

        using var page = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, page.StatusCode);
        Assert.IsEmpty(log.WarningsFromTheApp);
    }

    [TestMethod]
    [DataRow("NoSingleObjectId")]
    [DataRow("ReservedSessionClaim")]
    [DataRow("ClaimTypesDifferOnlyInCase")]
    [DataRow("TokenRejected")]
    public async Task ARefusedTokenLeavesOneWarningWithItsReasonAndNothingFromTheToken(string reason)
    {
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = ["Requester"] };
        switch (reason)
        {
            case "NoSingleObjectId":
                entra.ObjectId = null;
                break;
            case "ReservedSessionClaim":
                entra.ExtraClaims["platform_user_id"] = "999";
                break;
            case "ClaimTypesDifferOnlyInCase":
                entra.ExtraClaims["Roles"] = "Admin";
                break;
            case "TokenRejected":
                entra.Audience = "api://another-application";
                break;
            default:
                Assert.Fail("Unknown reason " + reason);
                break;
        }

        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();

        using var callback = await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken);

        Assert.AreEqual(SignInFailedPath, callback.Headers.Location?.OriginalString);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("SignInFailed", warning.EventName);
        Assert.Contains("Reason=" + reason, warning.Values);
        Assert.IsNull(warning.Exception);
        AssertNoErrorLine(log);
        AssertNothingPersonal(log.Lines, entra);
    }

    [TestMethod]
    [DataRow("ProtocolValidationFailed")]
    [DataRow("IdTokenInAuthorizationResponse")]
    public async Task ARefusedNonceLeavesOneWarningWithItsReasonAndNothingFromTheToken(string reason)
    {
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();

        using var callback = reason == "ProtocolValidationFailed"
            ? await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken, tokenNonce: "nonce-of-no-sign-in")
            : await EntraSignIn.PostCallbackAsync(client, TestContext.CancellationToken, authorizationIdToken: entra.CreateIdToken("nonce-of-no-sign-in"));

        Assert.AreEqual(SignInFailedPath, callback.Headers.Location?.OriginalString);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("SignInFailed", warning.EventName);
        Assert.Contains("Reason=" + reason, warning.Values);
        Assert.Contains("ProtocolError=none", warning.Values);
        Assert.IsNull(warning.Exception);
        AssertNoErrorLine(log);
        AssertNothingPersonal(log.Lines, entra);
        foreach (var line in log.Lines)
        {
            Assert.DoesNotContain("nonce-of-no-sign-in", line.Everything, $"{line.Category} logged the token's nonce.");
        }
    }

    [TestMethod]
    [DataRow("access_denied", "access_denied")]
    [DataRow("invalid_client", "invalid_client")]
    [DataRow("someone@example.invalid", "unrecognized")]
    public async Task AnErrorFromEntraLeavesOneWarningWithItsCodeAndNoLineWithItsDescription(string error, string logged)
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        var state = await ChallengeStateAsync(client);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["error"] = error,
            ["error_description"] = EntraDescription,
            ["state"] = state,
        });

        using var callback = await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, TestContext.CancellationToken);
        var page = await client.GetStringAsync(callback.Headers.Location!, TestContext.CancellationToken);

        Assert.AreEqual(SignInFailedPath, callback.Headers.Location?.OriginalString);
        Assert.DoesNotContain("AADSTS50105", page);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("SignInFailed", warning.EventName);
        Assert.Contains("Reason=IdentityProviderError", warning.Values);
        Assert.Contains("ProtocolError=" + logged, warning.Values);
        AssertNoErrorLine(log);
        AssertNoLineCarriesTheDescription(log);
    }

    // A provider-specific rule beats every category rule in appsettings.json, as the Windows Event Log provider's own Warning rule does.
    [TestMethod]
    [DataRow("access_denied")]
    [DataRow("someone@example.invalid")]
    public async Task AnErrorFromEntraReachesNoProviderWithItsDescriptionEvenUnderItsOwnRule(string error)
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(configureServices: services =>
        {
            services.AddSingleton<ILoggerProvider>(log);
            services.Configure<LoggerFilterOptions>(options => options.AddFilter<LogRecorder>(null, LogLevel.Warning));
        });
        using var client = factory.CreateHttpsClient();
        var state = await ChallengeStateAsync(client);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["error"] = error,
            ["error_description"] = EntraDescription,
            ["state"] = state,
        });

        using var callback = await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, TestContext.CancellationToken);

        Assert.AreEqual(SignInFailedPath, callback.Headers.Location?.OriginalString);
        Assert.IsNotEmpty(log.WarningsFromTheApp, "The recorder received nothing, so the check below proves nothing.");
        AssertNoLineCarriesTheDescription(log);
    }

    // Entra's state and neither a code nor an error: the handler's own checks fail, and they throw the type Entra's errors do.
    [TestMethod]
    public async Task ACallbackWithAValidStateAndNoCodeIsAProtocolValidationFailureNotAnEntraError()
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        var state = await ChallengeStateAsync(client);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["state"] = state });

        using var callback = await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, TestContext.CancellationToken);

        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.Contains("Reason=ProtocolValidationFailed", warning.Values);
        Assert.Contains("ProtocolError=none", warning.Values);
        Assert.AreEqual(SignInFailedPath, callback.Headers.Location?.OriginalString);
        AssertNoErrorLine(log);
    }

    [TestMethod]
    public async Task AJunkCallbackLeavesOneWarningAndNoLineWithWhatItPosted()
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["error"] = "access_denied",
            ["error_description"] = EntraDescription,
            ["state"] = "not-a-state-this-host-issued",
        });

        using var callback = await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, TestContext.CancellationToken);

        Assert.AreEqual(SignInFailedPath, callback.Headers.Location?.OriginalString);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("SignInFailed", warning.EventName);
        AssertNoErrorLine(log);
        AssertNoLineCarriesTheDescription(log);
    }

    // A browser asks for /favicon.ico after every page, so logging it would double the line for each page a roleless user opens.
    [TestMethod]
    public async Task AnAccountWithoutAnAppRoleAskingForAFileNoEndpointServesLeavesNoWarning()
    {
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = [] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);

        using var favicon = await client.GetAsync(new Uri("/favicon.ico", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual("/access-denied", favicon.Headers.Location?.AbsolutePath);
        Assert.IsEmpty(log.WarningsFromTheApp);
    }

    private async Task<string> ChallengeStateAsync(HttpClient client)
    {
        using var challenge = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        return QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();
    }

    private static void AssertNoErrorLine(LogRecorder log)
    {
        var errors = log.Lines.Where(line => line.Level >= LogLevel.Error).Select(line => line.Category).ToList();
        Assert.IsEmpty(errors, "A failed sign-in is not an error: " + string.Join(", ", errors));
    }

    private static void AssertNoLineCarriesTheDescription(LogRecorder log)
    {
        foreach (var line in log.Lines)
        {
            Assert.DoesNotContain("someone@example.invalid", line.Everything, $"{line.Category} logged Entra's error description.");
            Assert.DoesNotContain("AADSTS50105", line.Everything, $"{line.Category} logged Entra's error description.");
        }
    }

    private static void AssertNothingPersonal(IEnumerable<LogLine> lines, LocalEntra entra)
    {
        foreach (var line in lines)
        {
            foreach (var personal in new[] { entra.Name, LocalEntra.UserName, LocalEntra.DefaultObjectId, entra.LastIdToken })
            {
                if (!string.IsNullOrEmpty(personal))
                {
                    Assert.DoesNotContain(personal, line.Everything, $"{line.Category} logged a claim or the token.");
                }
            }
        }
    }
}
