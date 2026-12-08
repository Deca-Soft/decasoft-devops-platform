using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>For a test host's <c>CreateHost</c>; linked into the browser and functional tests.</summary>
internal static class NoConfigFileWatch
{
    // Host configuration reaches WebApplication.CreateBuilder as arguments, before it adds appsettings with a file watcher, which
    // Linux caps per user: https://learn.microsoft.com/aspnet/core/test/integration-tests#customize-the-webapplicationfactory-with-test-configurations
    public static IHostBuilder On(IHostBuilder builder) =>
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection([new("hostBuilder:reloadConfigOnChange", "false")]));
}
