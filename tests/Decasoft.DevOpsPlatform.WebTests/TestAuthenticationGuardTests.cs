using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class TestAuthenticationGuardTests
{
    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    [DataRow("Staging")]
    public void TheHostRefusesToStartWithATestSchemeOutsideTesting(string environment)
    {
        using var factory = new WebHostFactory(environment, useTestAuthentication: true);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains("'Test' comes from a test assembly", exception.Message);
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    public void TheHostRefusesToStartOutsideTestingWithASchemeFromAnyOtherAssembly(string environment)
    {
        using var factory = new WebHostFactory(environment, configureServices: services =>
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, SignsAnyoneIn>("Renamed", configureOptions: null));

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains("'Renamed'", exception.Message);
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    public void TheHostStartsOutsideTestingWithoutATestScheme(string environment)
    {
        using var factory = new WebHostFactory(environment);

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    // A test handler that lives outside any *.TestAuth assembly.
    private sealed class SignsAnyoneIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
