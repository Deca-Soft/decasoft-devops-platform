using System.Net;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using global::Azure.Core;
using global::Azure.Core.Pipeline;
using global::Azure.Identity;
using global::Azure.ResourceManager;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class PreviewIdentityTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid InventoryClient = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid PreviewClient = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void AnUnsetPreviewIdentityStartsTheHost()
    {
        var result = Validate(new PreviewIdentityOptions());

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod]
    [DataRow(PreviewCredentialKind.ManagedIdentity)]
    [DataRow(PreviewCredentialKind.CertificateFile)]
    public void ThePreviewIdentityCanNotBeTheInventorysIdentity(PreviewCredentialKind credential)
    {
        var path = Path.GetTempFileName();
        try
        {
            var result = Validate(new PreviewIdentityOptions { Credential = credential, TenantId = Tenant, ClientId = InventoryClient, CertificatePath = path });

            Assert.IsTrue(result.Failed);
            Assert.Contains("Azure:Preview:ClientId names the inventory's identity", result.FailureMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void AManagedIdentityOfItsOwnStartsTheHost()
    {
        var result = Validate(new PreviewIdentityOptions { Credential = PreviewCredentialKind.ManagedIdentity, TenantId = Tenant, ClientId = PreviewClient });

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod]
    public void ACertificateFileThatExistsStartsTheHost()
    {
        var path = Path.GetTempFileName();
        try
        {
            var result = Validate(new PreviewIdentityOptions { Credential = PreviewCredentialKind.CertificateFile, TenantId = Tenant, ClientId = PreviewClient, CertificatePath = path });

            Assert.IsTrue(result.Succeeded);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(null, "must be an absolute path")]
    [DataRow("certs/preview.pem", "must be an absolute path")]
    [DataRow("Z:/no-such-folder-dop99/preview.pem", "names no file")]
    public void ACertificatePathThatNamesNoFileFailsTheStartWithoutRepeatingThePath(string? path, string expected)
    {
        var result = Validate(new PreviewIdentityOptions { Credential = PreviewCredentialKind.CertificateFile, TenantId = Tenant, ClientId = PreviewClient, CertificatePath = path });

        Assert.IsTrue(result.Failed);
        Assert.Contains(expected, result.FailureMessage);
        Assert.DoesNotContain("preview.pem", result.FailureMessage);
    }

    [TestMethod]
    public void AnIncompleteIdentityFailsTheStart()
    {
        var result = Validate(new PreviewIdentityOptions { Credential = PreviewCredentialKind.ManagedIdentity });

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:Preview:TenantId", result.FailureMessage);
        Assert.Contains("Azure:Preview:ClientId", result.FailureMessage);
    }

    // The inventory's credential can't even be built here; previews still sign in, with their own (unconfigured) identity.
    [TestMethod]
    public async Task PreviewsSignInWithThePreviewIdentityNeverTheInventorys()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Azure:Credential"] = "None" }).Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration).AddAzureAdapters()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var _ = services;

        var preview = services.GetRequiredService<IPreviewService>();
        var error = await Assert.ThrowsExactlyAsync<PreviewFailedException>(() => preview.PreviewAsync(DeploymentFixture.Prepare(), TestContext.CancellationToken));

        Assert.AreEqual(PreviewFailureCodes.IdentityUnavailable, error.FailureCode);
        Assert.ThrowsExactly<InvalidOperationException>(() => services.GetRequiredService<ArmClient>(), "The inventory's client has no credential.");
    }

    [TestMethod]
    public async Task AnAzureRefusalBecomesItsCodeAndNeverItsMessage()
    {
        const string message = "The template's value s3cr3t-marker of stbilling01 is invalid.";
        var handler = new AnswerEveryRequest(HttpStatusCode.BadRequest, $$$"""{"error":{"code":"InvalidTemplateDeployment","message":"{{{message}}}"}}""");
        var preview = new ArmWhatIfPreviewService(ArmOver(handler, new FixedToken()));

        var error = await Assert.ThrowsExactlyAsync<PreviewFailedException>(() => preview.PreviewAsync(DeploymentFixture.Prepare(), TestContext.CancellationToken));

        Assert.IsGreaterThan(0, handler.Requests, "The refusal came from the HTTP answer.");
        Assert.AreEqual($"{PreviewFailureCodes.AzureError}|InvalidTemplateDeployment", $"{error.FailureCode}|{error.AzureErrorCode}");
        Assert.DoesNotContain("marker", error.ToString());
        Assert.IsNull(error.InnerException);
    }

    [TestMethod]
    public async Task AnIdentityThatCanNotSignInIsRecordedAsUnavailable()
    {
        var handler = new AnswerEveryRequest(HttpStatusCode.OK, "{}");
        var preview = new ArmWhatIfPreviewService(ArmOver(handler, new RefusingToken()));

        var error = await Assert.ThrowsExactlyAsync<PreviewFailedException>(() => preview.PreviewAsync(DeploymentFixture.Prepare(), TestContext.CancellationToken));

        Assert.AreEqual(PreviewFailureCodes.IdentityUnavailable, error.FailureCode);
        Assert.AreEqual(0, handler.Requests, "Nothing reached Azure without a token.");
    }

    private static ValidateOptionsResult Validate(PreviewIdentityOptions options) =>
        new PreviewIdentityOptionsValidator(Options.Create(new AzureAdapterOptions
        {
            Credential = AzureCredentialKind.CertificateFromUserStore,
            TenantId = Tenant,
            ClientId = InventoryClient,
            CertificateThumbprint = "00",
        })).Validate(name: null, options);

    private static ArmClient ArmOver(HttpMessageHandler handler, TokenCredential credential)
    {
        var options = new ArmClientOptions { Transport = new HttpClientTransport(new HttpClient(handler)) };
        options.Retry.MaxRetries = 0;
        return new ArmClient(credential, defaultSubscriptionId: null, options);
    }

    private sealed class AnswerEveryRequest(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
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
