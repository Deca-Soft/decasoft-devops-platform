var builder = DistributedApplication.CreateBuilder(args);

// Local development uses the developer's own SQL Server (connection string "platformdb" in
// appsettings.Development.json, Windows authentication, no secrets). Docker stays for
// integration tests with Testcontainers. Azure SQL in the cloud.
var platformDb = builder.AddConnectionString("platformdb");

builder.AddDotnetProject("web", "../Decasoft.DevOpsPlatform.Hosts.Web/Decasoft.DevOpsPlatform.Hosts.Web.csproj")
    .WithReference(platformDb);

await builder.Build().RunAsync();
