using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.UnitTests.Blueprints;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

[TestClass]
public sealed class PreviewExecutionTests
{
    private const string Group = "/subscriptions/0b1f6c2e-5a7d-4e8f-9c3b-2d4a6e8f0a1c/resourceGroups/rg-billing-dev/providers/";
    private const string Server = Group + "Microsoft.Sql/servers/devopsapp-sql";
    private const string Database = Server + "/databases/DevopsAppDb";
    private const string KeptRule = Server + "/firewallRules/allow-20-42-1-7";
    private const string DroppedRule = Server + "/firewallRules/allow-52-160-9-9";
    private const string RuleWhatIfIgnores = Server + "/firewallRules/allow-40-1-1-1";

    public TestContext TestContext { get; set; } = null!;

    // The resource group what-if never shows a stack's deletes (docs/08-review C11): the preview reads what the stack holds, and
    // each held resource the template no longer deploys is a Delete, also one the what-if listed as Ignore.
    [TestMethod]
    public async Task ASqlPreviewShowsEachFirewallRuleTheStackHoldsAndTheNewVersionDroppedAsADelete()
    {
        var whatIf = new PreviewResult(
        [
            new(Server, PredictedChangeKind.NoChange, null),
            new(Database, PredictedChangeKind.NoChange, null),
            new(KeptRule, PredictedChangeKind.NoChange, null),
            new(RuleWhatIfIgnores, PredictedChangeKind.Ignore, null),
        ]);
        var stack = Holding(Server, Database, KeptRule, DroppedRule.ToUpperInvariant(), RuleWhatIfIgnores);

        var result = await Execution(whatIf, stack).RunAsync(SqlClaim(), TestContext.CancellationToken);

        CollectionAssert.AreEquivalent(
            new List<PredictedChange>
            {
                new(Server, PredictedChangeKind.NoChange, null),
                new(Database, PredictedChangeKind.NoChange, null),
                new(KeptRule, PredictedChangeKind.NoChange, null),
                new(RuleWhatIfIgnores, PredictedChangeKind.Delete, null),
                new(DroppedRule.ToUpperInvariant(), PredictedChangeKind.Delete, null),
            },
            result.Changes.ToList());
    }

    // databaseName is kept across versions, and the stack may delete only firewall rules: another name would delete the database.
    [TestMethod]
    public async Task APreviewThatWouldDeleteATypeTheBlueprintDoesNotNameFails()
    {
        var whatIf = new PreviewResult([new(Server, PredictedChangeKind.NoChange, null), new(Server + "/databases/OtherDb", PredictedChangeKind.Create, null)]);

        var error = await Assert.ThrowsExactlyAsync<PreviewFailedException>(
            () => Execution(whatIf, Holding(Server, Database)).RunAsync(SqlClaim(), TestContext.CancellationToken));

        Assert.AreEqual(PreviewFailureCodes.DeletesWhatTheBlueprintKeeps, error.FailureCode);
        Assert.IsNull(error.AzureErrorCode);
    }

    [TestMethod]
    public async Task WithNoStackYetTheWhatIfIsThePreview()
    {
        var whatIf = new PreviewResult([new(Server, PredictedChangeKind.Create, null), new(Database, PredictedChangeKind.Create, null)]);

        var result = await Execution(whatIf, stack: null).RunAsync(SqlClaim(), TestContext.CancellationToken);

        CollectionAssert.AreEqual(whatIf.Changes.ToList(), result.Changes.ToList());
    }

    [TestMethod]
    public async Task AStackThatOnlyDetachesIsNeverRead()
    {
        var inputs = DeploymentFixture.Inputs();
        var whatIf = new PreviewResult([]);
        var stacks = new FakeVerificationReader();

        await new PreviewExecution(BlueprintFiles.Gate(), new AnsweringPreview(whatIf), stacks).RunAsync(Claim(inputs, StackSettings.Default), TestContext.CancellationToken);

        Assert.AreEqual(0, stacks.Calls);
    }

    [TestMethod]
    [DataRow(VerificationFailureCodes.AzureError, PreviewFailureCodes.AzureError)]
    [DataRow(VerificationFailureCodes.IdentityUnavailable, PreviewFailureCodes.IdentityUnavailable)]
    public async Task AStackReadAzureRefusedFailsThePreviewWithTheCodeOnly(string readFailure, string expected)
    {
        var stacks = new FakeVerificationReader { Failure = new VerificationFailedException(readFailure, "AuthorizationFailed") };

        var error = await Assert.ThrowsExactlyAsync<PreviewFailedException>(
            () => new PreviewExecution(BlueprintFiles.Gate(), new AnsweringPreview(new PreviewResult([])), stacks).RunAsync(SqlClaim(), TestContext.CancellationToken));

        Assert.AreEqual(expected, error.FailureCode);
        Assert.AreEqual("AuthorizationFailed", error.AzureErrorCode);
    }

    private static PreviewExecution Execution(PreviewResult whatIf, StackReading? stack) =>
        new(BlueprintFiles.Gate(), new AnsweringPreview(whatIf), new FakeVerificationReader { Stack = stack });

    private static StackReading Holding(params string[] resourceIds) =>
        new("Succeeded", [.. resourceIds.Select(id => new StackResource(id, StackResourceState.Applied, ErrorCode: null))]);

    private static ClaimedPreview SqlClaim()
    {
        var inputs = DeploymentFixture.Inputs(SqlDatabasePrivateTests.ValidValues()) with { BlueprintKey = "sql-database-private" };
        return Claim(inputs, BlueprintRegistry.SqlDatabasePrivate.StackSettings);
    }

    private static ClaimedPreview Claim(DeploymentInputs inputs, StackSettings settings)
    {
        var prepared = PreparedDeployment.Prepare(BlueprintFiles.Gate(), inputs);
        var hash = ApprovalBundle.Create(prepared, settings, DeploymentScriptGenerator.Version).Sha256;
        return new ClaimedPreview(1, inputs.RequestId, 1, hash, PreviewDeployment.Write(inputs, settings), DateTimeOffset.UnixEpoch.AddHours(1));
    }

    private sealed class AnsweringPreview(PreviewResult result) : IPreviewService
    {
        public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken) => Task.FromResult(result);
    }
}
