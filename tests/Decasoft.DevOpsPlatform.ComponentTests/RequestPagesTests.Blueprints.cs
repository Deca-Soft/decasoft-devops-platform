using Bunit;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// sql-database-private's stack deletes the firewall rules a new version drops, and a new version keeps its database name.
public sealed partial class RequestPagesTests
{
    private const string SqlServer = "devopsapp-sql";

    [TestMethod]
    public void ASqlRequestFromTheFormIsSavedAndPreviewedWithItsBlueprintsStackSettingThatDeletesDroppedRules()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(SqlForm("billing", environmentId: 2));
        var created = new Queue<int>([41, 1]);
        Runner.AnswerWith<ChangeRequestDrafts, int>(() => Task.FromResult(created.Dequeue()));
        Runner.Answer<ChangeRequestDrafts, ChangeRequestDetailDto>(Page(isMine: true, status: ChangeRequestStatus.Draft).Request);
        Runner.AnswerWith<RequestPreviews, int>(() => Task.FromResult(1));
        using var context = CreateContext();
        var page = context.Render<NewRequest>();
        FillSqlForm(page, SqlServer);

        page.Find($"[data-testid={TestIds.NewRequestCreate}]").Click();
        WaitForTheDispatcher(page);

        var sent = Runner.CallsTo<ChangeRequestDrafts, int>().Concat(Runner.CallsTo<RequestPreviews, int>()).Where(call => call.Captured.OfType<DeploymentInputs>().Any()).ToList();
        Assert.HasCount(2, sent);
        Assert.IsTrue(sent.All(call => call.Captured.OfType<StackSettings>().Single().ActionOnUnmanage == ActionOnUnmanage.DeleteResources));
    }

    // stack-devopsapp.e1.sql-database-private.<server> leaves 50 characters for the server name.
    [TestMethod]
    public void AServerNameLongerThanTheStackNameLeavesRoomForIsRefusedBeforeAnythingIsSent()
    {
        Runner.Answer<ChangeRequestViews, RequestFormDto>(SqlForm("devopsapp", environmentId: 1));
        using var context = CreateContext();
        var page = context.Render<NewRequest>();
        FillSqlForm(page, new string('a', 55));
        Assert.Contains("1 to 50 characters", page.Markup);

        page.Find($"[data-testid={TestIds.NewRequestCreate}]").Click();
        WaitForTheDispatcher(page);

        Assert.Contains("Use at most 50 characters here", page.Markup);
        Assert.IsFalse(Runner.WasCalled<ChangeRequestDrafts, int>());
    }

    [TestMethod]
    public void ANewVersionOfASqlRequestKeepsItsServerAndDatabaseNamesAndIsSavedWithItsBlueprintsStackSetting()
    {
        Decides(false);
        var values = new Dictionary<string, string?> { ["serverName"] = SqlServer, ["databaseName"] = "DevopsAppDb" };
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(Page(isMine: true, status: ChangeRequestStatus.Draft) with
        {
            Blueprint = SqlBlueprint(),
            InstanceName = SqlServer,
            Deployment = new RequestDeploymentDto(BlueprintRegistry.SqlDatabasePrivate.Key, 1, values, Script: null, ScriptRefusalCode: null),
        });
        Runner.AnswerWith<ChangeRequestDrafts, int>(() => Task.FromResult(2));
        Runner.AnswerWith<RequestPreviews, int>(() => Task.FromResult(1));
        using var context = CreateContext();
        var page = RenderDetail(context);

        page.Find($"[data-testid={TestIds.RequestEditParameters}]").Click();
        var database = page.WaitForElement("[data-field='databaseName']");
        Assert.AreEqual("DevopsAppDb", database.QuerySelector(".locked")?.TextContent);
        Assert.IsNull(database.QuerySelector("input"));
        page.Find($"[data-testid={TestIds.RequestSaveVersion}]").Click();
        WaitForTheDispatcher(page);

        var saved = Runner.CallsTo<ChangeRequestDrafts, int>().Single();
        Assert.AreEqual("DevopsAppDb", saved.Captured.OfType<DeploymentInputs>().Single().Values["databaseName"]);
        Assert.AreEqual(ActionOnUnmanage.DeleteResources, saved.Captured.OfType<StackSettings>().Single().ActionOnUnmanage);
    }

    private static void FillSqlForm(IRenderedComponent<NewRequest> page, string serverName)
    {
        page.Find($"[data-testid={TestIds.NewRequestProject}]").Change("1");
        page.WaitForElement($"[data-testid={TestIds.NewRequestEnvironment}] option[value]:not([value=''])");
        var environment = page.Find($"[data-testid={TestIds.NewRequestEnvironment}] option[value]:not([value=''])").GetAttribute("value")!;
        page.Find($"[data-testid={TestIds.NewRequestEnvironment}]").Change(environment);
        page.WaitForElement("[data-field='serverName']").Change(serverName);
        WaitForTheDispatcher(page);
        page.Find("[data-field='databaseName']").Change("DevopsAppDb");
        WaitForTheDispatcher(page);
    }

    private static RequestFormDto SqlForm(string projectKey, int environmentId) => new(
        [new FormProjectDto(1, projectKey, "Platform", [new FormEnvironmentDto(environmentId, 1, "dev", EnvironmentKind.Dev, false, Subscription, "rg-platform-dev")])],
        [SqlBlueprint()],
        MoreThanListed: false);

    private static BlueprintDto SqlBlueprint() => new(
        BlueprintRegistry.SqlDatabasePrivate.Key,
        BlueprintRegistry.SqlDatabasePrivate.Version,
        BlueprintRegistry.SqlDatabasePrivate.Title,
        [EnvironmentKind.Dev],
        [
            new BlueprintFieldDto("serverName", IsInstance: true, Choices: null, MinLength: 1, MaxLength: 63, BlueprintRegistry.LowerCaseLettersDigitsAndHyphens,
                BlueprintRegistry.NoEdgeHyphenPattern, BlueprintRegistry.NoEdgeHyphenHint),
            new BlueprintFieldDto("databaseName", IsInstance: false, Choices: null, MinLength: 1, MaxLength: 128, BlueprintRegistry.LettersDigitsHyphensAndUnderscores, IsKept: true),
        ]);
}
