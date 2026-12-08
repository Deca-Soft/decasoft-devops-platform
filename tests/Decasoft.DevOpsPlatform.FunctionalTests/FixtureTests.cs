using System.Net;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

// The suite's own safety rails, which need no database, provider or host.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(Functional.EnabledVariable)]
public sealed class FixtureTests
{
    [TestInitialize]
    public void RequireEnabled() => Functional.RequireEnabled();

    [TestMethod]
    public void ThePortHelperSkipsThePortsOfTheAppRunByHandEvenWhenTheSystemOffersThem()
    {
        int[] reserved = [7082, 7092, 7190];
        var offered = new List<int>();

        var port = LoopbackPorts.Free(() =>
        {
            offered.Add(offered.Count < reserved.Length ? reserved[offered.Count] : FromTheSystem());
            return offered[^1];
        });

        CollectionAssert.AreEqual(reserved, offered.Take(reserved.Length).ToArray());
        Assert.AreEqual(offered[^1], port);
        CollectionAssert.DoesNotContain(reserved, port);
    }

    [TestMethod]
    public async Task TheCleanupRefusesToDeleteADatabaseNotNamedForTheseTests()
    {
        // Port 1 on loopback refuses at once: had the name check been skipped, nothing could have been deleted.
        var other = new SqlConnectionStringBuilder("Server=tcp:127.0.0.1,1;Integrated Security=true;Connect Timeout=1") { InitialCatalog = "DecasoftDevOpsPlatformDb" };

        var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => FunctionalDatabase.DropAsync(other.ConnectionString));

        Assert.Contains("DecasoftDevOpsPlatformDb", refusal.Message);
    }

    [TestMethod]
    public async Task TheClassCleanupRunsEveryStepAndKeepsEachFailureInOrder()
    {
        var hostStopFailure = new InvalidOperationException("host stop");
        var dropFailure = new TimeoutException("drop");
        var providerStopped = false;

        var failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => ClassFixture.RunEveryStepAsync(
            () => throw hostStopFailure,
            () =>
            {
                providerStopped = true;
                return Task.CompletedTask;
            },
            () => throw dropFailure));

        Assert.IsTrue(providerStopped);
        CollectionAssert.AreEqual(new Exception[] { hostStopFailure, dropFailure }, failure.InnerExceptions.ToArray());
    }

    [TestMethod]
    public async Task TheClassCleanupThrowsALoneFailureAsItself()
    {
        var dropFailure = new TimeoutException("drop");

        var failure = await Assert.ThrowsExactlyAsync<TimeoutException>(() => ClassFixture.RunEveryStepAsync(
            () => Task.CompletedTask,
            () => throw dropFailure));

        Assert.AreSame(dropFailure, failure);
    }

    private static int FromTheSystem()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
