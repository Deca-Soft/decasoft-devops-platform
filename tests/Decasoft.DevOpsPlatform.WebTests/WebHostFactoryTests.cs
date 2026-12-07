using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

// Each file watcher holds an inotify instance on Linux, 128 per user on the CI agents.
[TestClass]
public sealed class WebHostFactoryTests
{
    [TestMethod]
    [DataRow(WebHostFactory.TestingEnvironment)]
    [DataRow("Development")]
    [DataRow("Production")]
    public async Task TheWebHostWatchesNoConfigurationFile(string environment)
    {
        await using var factory = new WebHostFactory(environment);

        var files = ConfigurationFiles(factory.Services);

        Assert.Contains("appsettings.json", files.Select(file => file.Path));
        Assert.IsEmpty(files.Where(file => file.ReloadOnChange).Select(file => file.Path));
    }

    [TestMethod]
    public async Task TheLocalProviderWatchesNoConfigurationFile()
    {
        await using var provider = new LocalOidcFactory();

        var files = ConfigurationFiles(provider.Services);

        Assert.Contains("appsettings.json", files.Select(file => file.Path));
        Assert.IsEmpty(files.Where(file => file.ReloadOnChange).Select(file => file.Path));
    }

    [TestMethod]
    public void AWebHostThatRefusesToStartIsDisposed()
    {
        var container = new CapturingProviderFactory();
        using var factory = new WebHostFactory("Production", useTestAuthentication: true, serviceProviderFactory: container);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateHttpsClient());

        Assert.Contains("'Test' comes from a test assembly", exception.Message);
        Assert.IsNotNull(container.Provider);
        Assert.Throws<ObjectDisposedException>(() => container.Provider.GetService<IConfiguration>());
    }

    private static List<FileConfigurationSource> ConfigurationFiles(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        Assert.IsInstanceOfType<IConfigurationRoot>(configuration);
        return ((IConfigurationRoot)configuration).Providers.OfType<FileConfigurationProvider>().Select(provider => provider.Source).ToList();
    }

    private sealed class CapturingProviderFactory : IServiceProviderFactory<IServiceCollection>
    {
        public ServiceProvider? Provider { get; private set; }

        public IServiceCollection CreateBuilder(IServiceCollection services) => services;

        public IServiceProvider CreateServiceProvider(IServiceCollection containerBuilder) =>
            Provider = containerBuilder.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}
