using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// sql-database-private keeps databaseName, as every blueprint keeps its instance: its stack deletes what a new version drops.
public sealed partial class ChangeRequestServiceTests
{
    private const string SqlServer = "devopsapp-sql";

    [TestMethod]
    public async Task ANewVersionThatChangesAKeptValueIsRefusedAndNothingIsSaved()
    {
        var setup = new Setup();
        var requestId = await SqlRequestWithPreviewedVersionAsync(setup);

        var error = await CodeAsync(() => AddSqlVersionAsync(setup, requestId, SqlValues(databaseName: "OtherDb")));

        Assert.AreEqual(ChangeRequestErrorCodes.KeptValueChanged, error);
        Assert.AreEqual(1, setup.Request(requestId).VersionCount);
    }

    [TestMethod]
    public async Task ANewVersionThatKeepsTheKeptValuesMayChangeTheAddresses()
    {
        var setup = new Setup();
        var requestId = await SqlRequestWithPreviewedVersionAsync(setup);

        var number = await AddSqlVersionAsync(setup, requestId, SqlValues(allowedAddresses: "20.42.1.7"));

        Assert.AreEqual(2, number);
    }

    // A version saved without a preview holds no stored values; the newest version that has one is what a new version keeps.
    [TestMethod]
    public async Task TheKeptValueIsTheNewestPreviewedVersionsEvenPastAVersionThatWasNeverPreviewed()
    {
        var setup = new Setup();
        var requestId = await SqlRequestWithPreviewedVersionAsync(setup);
        await AddSqlVersionAsync(setup, requestId, SqlValues(allowedAddresses: "20.42.1.7"));

        var error = await CodeAsync(() => AddSqlVersionAsync(setup, requestId, SqlValues(databaseName: "OtherDb")));

        Assert.AreEqual(ChangeRequestErrorCodes.KeptValueChanged, error);
        Assert.AreEqual(2, setup.Request(requestId).VersionCount);
    }

    private static async Task<int> SqlRequestWithPreviewedVersionAsync(Setup setup)
    {
        var requestId = await setup.Drafts(new RequestUser(Requester, AppRoles.Requester))
            .CreateAsync(new(Guid.NewGuid(), DeploymentFixture.EnvironmentId, BlueprintRegistry.SqlDatabasePrivate.Key, SqlServer), CancellationToken.None);
        var values = SqlValues();
        await AddSqlVersionAsync(setup, requestId, values);
        var request = setup.Request(requestId);
        setup.Store.AddRun(PreviewRun.Queue(
            Guid.NewGuid(), requestId, request.VersionCount, request.LatestBundleHash!, Requester, PreviewDeployment.Write(SqlInputs(requestId, values), BlueprintRegistry.SqlDatabasePrivate.StackSettings), At));
        return requestId;
    }

    private static Task<int> AddSqlVersionAsync(Setup setup, int requestId, Dictionary<string, string?> values) =>
        setup.Drafts(new RequestUser(Requester, AppRoles.Requester)).AddVersionAsync(
            new(Guid.NewGuid(), requestId, setup.Request(requestId).Version), SqlInputs(requestId, values), BlueprintRegistry.SqlDatabasePrivate.StackSettings, CancellationToken.None);

    private static Dictionary<string, string?> SqlValues(string databaseName = "DevopsAppDb", string allowedAddresses = "20.42.1.7,52.160.9.1")
    {
        var values = SqlDatabasePrivateTests.ValidValues(SqlServer, allowedAddresses);
        values["databaseName"] = databaseName;
        return values;
    }

    private static DeploymentInputs SqlInputs(int requestId, Dictionary<string, string?> values) =>
        DeploymentFixture.Inputs(values, requestId: requestId) with { BlueprintKey = BlueprintRegistry.SqlDatabasePrivate.Key };
}
