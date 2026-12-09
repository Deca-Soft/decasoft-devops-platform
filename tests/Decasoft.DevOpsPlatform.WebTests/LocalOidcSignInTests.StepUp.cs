using System.Buffers.Text;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

// DOP-43: step-up verification through the real sign-in code and tools/LocalOidc.
public sealed partial class LocalOidcSignInTests
{
    private const string Subject = "request:5:aaaa";
    private static readonly string[] WithSecondFactor = ["pwd", "mfa"];
    private static readonly string[] PasswordOnly = ["pwd"];
    private const string StepUpPath = "/step-up?action=ApproveRequest&subject=" + Subject + "&returnUrl=%2Frequests%2F5";

    [TestMethod]
    public async Task TheStepUpChallengeAsksTheProviderForAFreshSignIn()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "approver");

        using var challenge = await client.GetAsync(new Uri(StepUpPath, UriKind.Relative), TestContext.CancellationToken);
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);

        Assert.AreEqual(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.AreEqual("login|0", $"{query["prompt"]}|{query["max_age"]}");
    }

    [TestMethod]
    public async Task AStepUpAddsTheVerificationForItsActionAndSubjectAndKeepsTheSessionsLifetime()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "approver");
        var before = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        using var callback = await PostSignInCallbackAsync(client, provider, "approver", startPath: StepUpPath);
        var after = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        Assert.AreEqual("/requests/5?stepUp=verified", callback.Headers.Location?.OriginalString);
        Assert.AreEqual(Claim(before, "platform_session_issued") + "|" + Claim(before, "platform_session_expires"), Claim(after, "platform_session_issued") + "|" + Claim(after, "platform_session_expires"));
        Assert.AreEqual("ApproveRequest|" + Subject, Claim(after, "platform_step_up_action") + "|" + Claim(after, "platform_step_up_subject"));
        CollectionAssert.AreEquivalent(WithSecondFactor, Claims(after, "platform_step_up_amr"));
        Assert.IsNotNull(Claim(after, "platform_step_up_auth_time"));
    }

    [TestMethod]
    public async Task AnOrdinarySignInCarriesNoVerificationEvenThoughItsTokenReportsASecondFactor()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();

        await SignInAsync(client, provider, "approver");
        var session = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        Assert.Contains("mfa", Claims(session, "amr"), "Arranged: the sign-in's own token reports a second factor.");
        Assert.IsEmpty(session.Claims.Where(claim => claim.Type.StartsWith("platform_step_up_", StringComparison.Ordinal)).ToArray());
    }

    [TestMethod]
    public async Task AStepUpWithoutASecondFactorIsRecordedAsSuchForTheGuardToRefuse()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "approver");

        using var callback = await PostSignInCallbackAsync(client, provider, "approver", new Dictionary<string, string?> { ["second_factor"] = "skip" }, StepUpPath);
        var session = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        Assert.AreEqual("/requests/5?stepUp=verified", callback.Headers.Location?.OriginalString);
        CollectionAssert.AreEqual(PasswordOnly, Claims(session, "platform_step_up_amr"));
    }

    [TestMethod]
    public async Task AStepUpSignedInWithAnotherAccountKeepsTheSessionAndGoesBackAsFailed()
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "approver");

        using var callback = await PostSignInCallbackAsync(client, provider, "admin", startPath: StepUpPath);
        var session = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        Assert.AreEqual("/requests/5?stepUp=failed", callback.Headers.Location?.OriginalString);
        Assert.AreEqual("Local Approver", session.Identity!.Name);
        Assert.IsNull(Claim(session, "platform_step_up_action"));
    }

    [TestMethod]
    public async Task AStepUpWhoseTokenHasNoAuthTimeKeepsTheSessionAndGoesBackAsFailedNamingTheMissingClaim()
    {
        var log = new LogRecorder();
        await using var provider = new LocalOidcFactory { OmitAuthTime = true };
        await using var factory = new WebHostFactory("Development", signInAuthority: provider, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "approver");

        using var callback = await PostSignInCallbackAsync(client, provider, "approver", startPath: StepUpPath);
        var session = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        Assert.AreEqual("/requests/5?stepUp=failed", callback.Headers.Location?.OriginalString);
        Assert.AreEqual("Local Approver", session.Identity!.Name);
        Assert.IsNull(Claim(session, "platform_step_up_action"));
        Assert.Contains("Reason=StepUpWithoutAuthTime", Assert.ContainsSingle(line => line.EventName == "SignInFailed", log.WarningsFromTheApp).Values);
    }

    [TestMethod]
    [DataRow("/step-up?action=ApproveRequest&subject=" + Subject + "&returnUrl=%2F%2Fsign-in.example.invalid")]
    [DataRow("/step-up?action=ApproveRequest&subject=" + Subject + "&returnUrl=https%3A%2F%2Fsign-in.example.invalid%2F")]
    [DataRow("/step-up?action=12&subject=" + Subject + "&returnUrl=%2Frequests%2F5")]
    [DataRow("/step-up?action=ApproveRequest&subject=request%205&returnUrl=%2Frequests%2F5")]
    public async Task AStepUpWithAReturnAddressOffThisAppOrAnUnknownActionOrSubjectIsRefused(string path)
    {
        await using var provider = new LocalOidcFactory();
        await using var factory = new WebHostFactory("Development", signInAuthority: provider);
        using var client = factory.CreateHttpsClient();
        await SignInAsync(client, provider, "approver");

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreNotEqual(HttpStatusCode.Redirect, response.StatusCode, "No challenge leaves for the provider.");
        Assert.IsEmpty(provider.TokenRequests.Skip(1).ToArray());
    }

    [TestMethod]
    [DataRow(null, new[] { "pwd", "mfa" })]
    [DataRow("skip", new[] { "pwd" })]
    public async Task TheLocalProviderReportsASecondFactorUnlessThePickerSkipsIt(string? secondFactor, string[] expected)
    {
        await using var provider = new LocalOidcFactory();
        using var client = provider.CreateProviderClient();
        var (verifier, challenge) = NewPkcePair();
        var picker = await client.GetStringAsync(AuthorizeUri(RedirectUri, challenge), TestContext.CancellationToken);
        var (action, fields) = ReadForm(picker);
        fields["user"] = "approver";
        if (secondFactor is not null)
        {
            fields["second_factor"] = secondFactor;
        }

        using var form = new FormUrlEncodedContent(fields);
        using var picked = await client.PostAsync(new Uri(action, UriKind.Relative), form, TestContext.CancellationToken);
        var (_, callbackFields) = ReadForm(await picked.Content.ReadAsStringAsync(TestContext.CancellationToken));
        using var redeemed = await RedeemAsync(client, callbackFields["code"], verifier);
        using var token = JsonDocument.Parse(await redeemed.Content.ReadAsStringAsync(TestContext.CancellationToken));
        var payload = token.RootElement.GetProperty("id_token").GetString()!.Split('.')[1];
        using var claims = JsonDocument.Parse(Encoding.UTF8.GetString(Base64Url.DecodeFromChars(payload)));

        CollectionAssert.AreEqual(expected, claims.RootElement.GetProperty("amr").EnumerateArray().Select(value => value.GetString()).ToArray());
    }

    private static string? Claim(ClaimsPrincipal principal, string type) => principal.FindFirst(type)?.Value;

    private static string[] Claims(ClaimsPrincipal principal, string type) => [.. principal.FindAll(type).Select(claim => claim.Value)];
}
