using System.Net;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

// The real callback, Program.cs and the logging configuration in appsettings.json, with a sink that sees what Azure would.
[TestClass]
public sealed class AccessLogTests
{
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

        Assert.AreNotEqual("/inventory", callback.Headers.Location?.OriginalString);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("SignInFailed", warning.EventName);
        Assert.Contains("Reason=" + reason, warning.Values);
        Assert.IsNull(warning.Exception);
        AssertNothingPersonal([warning], entra);
    }

    [TestMethod]
    [DataRow("access_denied", "access_denied")]
    [DataRow("invalid_client", "invalid_client")]
    [DataRow("someone@example.invalid", "unrecognized")]
    public async Task AnErrorFromEntraLeavesOneWarningWithItsCodeAndNotItsDescription(string error, string logged)
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        using var challenge = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        var state = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["error"] = error,
            ["error_description"] = EntraDescription,
            ["state"] = state,
        });

        using var callback = await client.PostAsync(new Uri("/signin-oidc", UriKind.Relative), form, TestContext.CancellationToken);

        Assert.AreNotEqual(HttpStatusCode.Redirect, callback.StatusCode);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("SignInFailed", warning.EventName);
        Assert.Contains("Reason=IdentityProviderError", warning.Values);
        Assert.Contains("ProtocolError=" + logged, warning.Values);
        Assert.DoesNotContain("someone@example.invalid", warning.Everything);
        Assert.DoesNotContain("AADSTS50105", warning.Everything);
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
