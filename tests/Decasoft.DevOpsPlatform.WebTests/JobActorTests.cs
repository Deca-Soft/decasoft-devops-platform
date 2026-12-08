using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

// The job-actor seam (DOP-191) as Program.cs registers it: a background scope records a result for the person who started the
// work, with no roles, and a scope never acts for two people.
[TestClass]
public sealed class JobActorTests
{
    [TestMethod]
    public async Task AJobScopeActingForAPersonRecordsTheirIdAndGrantsNoRoles()
    {
        await using var factory = new WebHostFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var user = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        Assert.ThrowsExactly<InvalidOperationException>(() => user.UserId, "Arranged: a job's scope acts for nobody.");

        scope.ServiceProvider.GetRequiredService<IJobActor>().ActAs(42);

        Assert.AreEqual(42, user.UserId);
        Assert.ThrowsExactly<InvalidOperationException>(() => user.Roles);
        Assert.ThrowsExactly<InvalidOperationException>(() => user.ObjectId);
    }

    [TestMethod]
    public async Task AScopeActsForOnePersonOnly()
    {
        await using var factory = new WebHostFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var actor = scope.ServiceProvider.GetRequiredService<IJobActor>();
        actor.ActAs(42);

        actor.ActAs(42);

        Assert.ThrowsExactly<InvalidOperationException>(() => actor.ActAs(43));
        Assert.AreEqual(42, scope.ServiceProvider.GetRequiredService<ICurrentUser>().UserId);
    }
}
