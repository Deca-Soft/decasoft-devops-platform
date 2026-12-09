using System.Net;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using global::Azure;
using global::Azure.Core;
using global::Azure.Core.Pipeline;
using global::Azure.Identity;
using global::Azure.ResourceManager;
using global::Azure.ResourceManager.Resources.DeploymentStacks.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

// DOP-170: what the platform sends Azure as the execution identity, how Azure's answers map to a run's codes, and the identity's
// settings at start.
[TestClass]
public sealed class PlatformRunExecutorTests
{
    private static readonly Guid RunKey = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid InventoryClient = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid PreviewClient = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ExecutionClient = Guid.Parse("55555555-5555-5555-5555-555555555555");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void TheStackTakesTheBundlesTemplateParametersAndSettingsAndATagNamingTheRun()
    {
        var settings = new StackSettings(DevOpsPlatform.Domain.Deployments.ActionOnUnmanage.DeleteResources, DenySettingsMode.DenyDelete, applyToChildScopes: true, [Guid.Parse("66666666-6666-6666-6666-666666666666")]);
        var bundle = ApprovalBundle.Create(DeploymentFixture.Prepare(), settings, DeploymentScriptGenerator.Version);

        var data = ArmDeploymentStackExecutor.StackData(bundle, RunKey);

        Assert.AreEqual(bundle.TemplateJson, data.Template.ToString());
        CollectionAssert.AreEquivalent(
            System.Text.Json.JsonDocument.Parse(bundle.ParametersFile).RootElement.GetProperty("parameters").EnumerateObject().Select(p => p.Name).ToArray(),
            data.Parameters.Keys.ToArray());
        Assert.AreEqual(
            $"{UnmanageActionResourceMode.Delete}|{UnmanageActionResourceGroupMode.Detach}|{DeploymentStackDenySettingsMode.DenyDelete}|True|66666666-6666-6666-6666-666666666666",
            $"{data.ActionOnUnmanage.Resources}|{data.ActionOnUnmanage.ResourceGroups}|{data.DenySettings.Mode}|{data.DenySettings.ApplyToChildScopes}|{string.Join(',', data.DenySettings.ExcludedPrincipals)}");
        Assert.AreEqual(RunKey.ToString("D"), data.Tags[ArmDeploymentStackExecutor.RunTag]);
    }

    [TestMethod]
    public void AStackIsThisRunsOnlyWhileItsTagNamesTheRunAndOnlyAzuresCodesAreKept()
    {
        var ours = Stack(DeploymentStackProvisioningState.Failed, RunKey.ToString("D"), new ResponseError("QuotaExceeded", "The secret abc123 is over quota."));
        var another = Stack(DeploymentStackProvisioningState.Succeeded, Guid.NewGuid().ToString("D"), error: null);
        var untagged = Stack(DeploymentStackProvisioningState.Succeeded, tag: null, error: null);

        var progress = ArmDeploymentStackExecutor.Progress(ours, RunKey);

        Assert.AreEqual("failed|QuotaExceeded", $"{progress?.ProvisioningState?.ToLowerInvariant()}|{progress?.AzureErrorCode}");
        Assert.IsTrue(progress!.Ended);
        Assert.IsFalse(progress.Succeeded);
        Assert.IsNull(ArmDeploymentStackExecutor.Progress(another, RunKey));
        Assert.IsNull(ArmDeploymentStackExecutor.Progress(untagged, RunKey));
    }

    [TestMethod]
    [DataRow("deploying", false)]
    [DataRow("Succeeded", true)]
    [DataRow("canceled", true)]
    [DataRow(null, false)]
    public void OnlyAzuresTerminalStatesEndARun(string? state, bool ended) =>
        Assert.AreEqual(ended, new DeploymentProgress(state, AzureErrorCode: null).Ended);

    [TestMethod]
    [DataRow(HttpStatusCode.Forbidden, "AuthorizationFailed", PlatformRunCodes.AzureRefused)]
    [DataRow(HttpStatusCode.BadRequest, "InvalidTemplate", PlatformRunCodes.AzureRefused)]
    [DataRow(HttpStatusCode.Conflict, "DeploymentStackInNonTerminalState", PlatformRunCodes.AzureRefused)]
    [DataRow(HttpStatusCode.InternalServerError, "InternalServerError", PlatformRunCodes.AzureUnavailable)]
    [DataRow(HttpStatusCode.TooManyRequests, "TooManyRequests", PlatformRunCodes.AzureUnavailable)]
    public async Task AnAnswerToTheSendIsARefusalOnlyWhenAzureRefusedTheRequestItself(HttpStatusCode status, string code, string failure)
    {
        var handler = new AnswerEveryRequest(status, "{\"error\":{\"code\":\"" + code + "\",\"message\":\"The value p@ssw0rd of the template is wrong.\"}}");
        var executor = Executor(handler, new FixedToken());

        var error = await Assert.ThrowsExactlyAsync<ExecutionFailedException>(() => executor.StartAsync(Bundle(), RunKey, TestContext.CancellationToken));

        Assert.AreEqual($"{failure}|{code}", $"{error.FailureCode}|{error.AzureErrorCode}");
        Assert.DoesNotContain("p@ssw0rd", error.Message);
        Assert.AreEqual("PUT", handler.Methods[0]);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Forbidden, "AuthorizationFailed", PlatformRunCodes.AzureRefused)]
    [DataRow(HttpStatusCode.TooManyRequests, "TooManyRequests", PlatformRunCodes.AzureUnavailable)]
    [DataRow(HttpStatusCode.InternalServerError, "InternalServerError", PlatformRunCodes.AzureUnavailable)]
    public async Task AReadAzureRefusesIsARefusalAndOnlyAnAnswerThatMayChangeIsUnclear(HttpStatusCode status, string code, string failure)
    {
        var handler = new AnswerEveryRequest(status, "{\"error\":{\"code\":\"" + code + "\",\"message\":\"No access.\"}}");
        var executor = Executor(handler, new FixedToken());

        var error = await Assert.ThrowsExactlyAsync<ExecutionFailedException>(() => executor.ReadAsync(DeploymentStackTarget.Of(Bundle()), RunKey, TestContext.CancellationToken));

        Assert.AreEqual($"{failure}|{code}", $"{error.FailureCode}|{error.AzureErrorCode}");
        Assert.AreEqual("GET", Assert.ContainsSingle(handler.Methods));
    }

    [TestMethod]
    public async Task TheExecutionClientSendsTheDeploymentOnceEvenWhenAzureAnswersWithAnErrorItWouldRetry()
    {
        var handler = new AnswerEveryRequest(HttpStatusCode.ServiceUnavailable, """{"error":{"code":"ServiceUnavailable","message":"Busy."}}""");
        var executor = Executor(handler, new FixedToken());

        var error = await Assert.ThrowsExactlyAsync<ExecutionFailedException>(() => executor.StartAsync(Bundle(), RunKey, TestContext.CancellationToken));

        Assert.AreEqual(PlatformRunCodes.AzureUnavailable, error.FailureCode);
        Assert.AreEqual("PUT", Assert.ContainsSingle(handler.Methods), "A resent PUT could be taken twice and answered 409, which reads as a refusal.");
    }

    [TestMethod]
    public async Task AStackAzureDoesNotHaveReadsAsNoneOfThisRuns()
    {
        var executor = Executor(new AnswerEveryRequest(HttpStatusCode.NotFound, """{"error":{"code":"DeploymentStackNotFound","message":"Not found."}}"""), new FixedToken());

        Assert.IsNull(await executor.ReadAsync(DeploymentStackTarget.Of(Bundle()), RunKey, TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task AnIdentityThatCanNotSignInReachesNoAzureAndSaysSo()
    {
        var handler = new AnswerEveryRequest(HttpStatusCode.OK, "{}");
        var executor = Executor(handler, new RefusingToken());

        var signIn = await Assert.ThrowsExactlyAsync<ExecutionFailedException>(() => executor.CheckSignInAsync(TestContext.CancellationToken));
        var send = await Assert.ThrowsExactlyAsync<ExecutionFailedException>(() => executor.StartAsync(Bundle(), RunKey, TestContext.CancellationToken));

        Assert.AreEqual($"{PlatformRunCodes.IdentityUnavailable}|{PlatformRunCodes.IdentityUnavailable}", $"{signIn.FailureCode}|{send.FailureCode}");
        Assert.IsEmpty(handler.Methods);
    }

    [TestMethod]
    public void AnUnsetExecutionIdentityNeedsNoOtherSetting() =>
        Assert.IsTrue(Validate(new ExecutionIdentityOptions()).Succeeded);

    [TestMethod]
    public void TheExecutionIdentityOfItsOwnIsAccepted() =>
        Assert.IsTrue(Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.ManagedIdentity, ClientId = ExecutionClient }).Succeeded);

    [TestMethod]
    [DataRow("22222222-2222-2222-2222-222222222222", "Azure:Execution:ClientId names the inventory's identity (Azure:ClientId)")]
    [DataRow("33333333-3333-3333-3333-333333333333", "Azure:Execution:ClientId names the identity of Azure:Preview")]
    public void TheExecutionIdentityIsNeverTheInventorysOrThePreviews(string clientId, string refusal)
    {
        var result = Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.ManagedIdentity, ClientId = Guid.Parse(clientId) });

        Assert.IsTrue(result.Failed);
        Assert.Contains(refusal, result.FailureMessage ?? string.Empty);
    }

    [TestMethod]
    public void ACertificateFromTheUserStoreNeedsItsTenantAndThumbprint()
    {
        var result = Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.CertificateFromUserStore, ClientId = ExecutionClient });

        Assert.Contains("Azure:Execution:TenantId is required for CertificateFromUserStore.", result.FailureMessage ?? string.Empty);
        Assert.Contains("Azure:Execution:CertificateThumbprint is required for CertificateFromUserStore.", result.FailureMessage ?? string.Empty);
    }

    [TestMethod]
    public void TheDevelopersAzureCliNeedsOnlyItsTenant() =>
        Assert.IsTrue(Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.AzureCli, TenantId = Tenant }).Succeeded);

    [TestMethod]
    public void TheDevelopersAzureCliWithoutItsTenantIsRefused()
    {
        var result = Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.AzureCli });

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:Execution:TenantId is required for AzureCli.", result.FailureMessage ?? string.Empty);
    }

    [TestMethod]
    public void TheDevelopersAzureCliRefusesAClientIdItWouldIgnore()
    {
        var result = Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.AzureCli, TenantId = Tenant, ClientId = ExecutionClient });

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:Execution:ClientId is not used with AzureCli", result.FailureMessage ?? string.Empty);
    }

    [TestMethod]
    public void TheDevelopersAzureCliRefusesAThumbprintItWouldIgnore()
    {
        var result = Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.AzureCli, TenantId = Tenant, CertificateThumbprint = "00" });

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:Execution:CertificateThumbprint is not used with AzureCli", result.FailureMessage ?? string.Empty);
    }

    [TestMethod]
    public void RunsAndTheInventoryMayBothBeTheDevelopersAzureCli()
    {
        var inventory = new AzureAdapterOptions { Credential = AzureCredentialKind.AzureCli, TenantId = Tenant };

        var result = Validate(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.AzureCli, TenantId = Tenant }, inventory);

        Assert.IsTrue(result.Succeeded, result.FailureMessage);
    }

    [TestMethod]
    public void TheDevelopersAzureCliSignsInThroughTheAzureCliCredential() =>
        Assert.IsInstanceOfType<AzureCliCredential>(PreviewCredentialFactory.Create(new ExecutionIdentityOptions { Credential = PreviewCredentialKind.AzureCli, TenantId = Tenant }));

    private static ApprovalBundle Bundle() => ApprovalBundle.Create(DeploymentFixture.Prepare(), StackSettings.Default, DeploymentScriptGenerator.Version);

    private static global::Azure.ResourceManager.Resources.DeploymentStacks.DeploymentStackData Stack(DeploymentStackProvisioningState state, string? tag, ResponseError? error) =>
        ArmResourcesDeploymentStacksModelFactory.DeploymentStackData(
            provisioningState: state, error: error, tags: tag is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [ArmDeploymentStackExecutor.RunTag] = tag });

    private static ValidateOptionsResult Validate(ExecutionIdentityOptions options, AzureAdapterOptions? inventory = null) =>
        new ExecutionIdentityOptionsValidator(
            Options.Create(inventory ?? new AzureAdapterOptions { Credential = AzureCredentialKind.CertificateFromUserStore, TenantId = Tenant, ClientId = InventoryClient, CertificateThumbprint = "00" }),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Azure:Preview:ClientId"] = PreviewClient.ToString() }).Build())
            .Validate(name: null, options);

    private static ArmDeploymentStackExecutor Executor(HttpMessageHandler handler, TokenCredential credential)
    {
        var options = ArmDeploymentStackExecutor.ClientOptions();
        options.Transport = new HttpClientTransport(new HttpClient(handler));
        return new ArmDeploymentStackExecutor(new ArmClient(credential, defaultSubscriptionId: null, options), credential, NullLogger<ArmDeploymentStackExecutor>.Instance);
    }

    private sealed class AnswerEveryRequest(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<string> Methods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method.Method);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FixedToken : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("test-token", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }

    private sealed class RefusingToken : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new AuthenticationFailedException("The certificate was refused.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new AuthenticationFailedException("The certificate was refused.");
    }
}
