var builder = DistributedApplication.CreateBuilder(args);

// Local development only: SQL Server in a container (needs Docker). Azure SQL in the cloud.
var sql = builder.AddSqlServer("sql");
var platformDb = sql.AddDatabase("platformdb");

builder.AddDotnetProject("web", "../Decasoft.DevOpsPlatform.Hosts.Web/Decasoft.DevOpsPlatform.Hosts.Web.csproj")
    .WithReference(platformDb)
    .WaitFor(platformDb);

await builder.Build().RunAsync();
