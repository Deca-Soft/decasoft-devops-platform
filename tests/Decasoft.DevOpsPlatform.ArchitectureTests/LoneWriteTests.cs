using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// Over the syntax of the production sources: a save or bulk statement outside an operation passed to
/// <c>ExecuteInTransactionAsync</c> is retried on its own after a lost commit answer, so each one is reviewed and listed
/// here with why its repeat is harmless (docs/17 "Idempotency everywhere"). A call through a helper is found where the
/// helper makes it; the list names that helper.
/// </summary>
[TestClass]
public sealed class LoneWriteTests
{
    private static readonly string[] WriteMethods =
        ["SaveAsync", "SaveChangesAsync", "ExecuteUpdateAsync", "ExecuteDeleteAsync", "ExecuteSqlRawAsync", "ExecuteSqlInterpolatedAsync", "ExecuteSqlAsync"];

    private static readonly Dictionary<string, string> Reviewed = new(StringComparer.Ordinal)
    {
        ["EfUnitOfWork.cs:ExecuteInTransactionAsync"] = "The operation's own save, inside its transaction and the execution strategy.",
        ["EfUnitOfWork.cs:SaveAsync"] = "The unit of work's save itself.",
        ["InventorySync.cs:PassesGuardAsync"] = "Called only inside the operations of CompleteAsync and RemoveUnconfiguredGroupsAsync: the ledger row is saved before the delete, in the same transaction.",
        ["ChangeRequestDrafts.cs:StepAsync"] = "Inside the step KeyedRequestCommand.RunAsync passes to ExecuteInTransactionAsync: the audit entry is saved first, in the same transaction, so the notifications can name its id.",
        ["ChangeRequestApprovals.cs:DecideAsync"] = "Inside the decision KeyedRequestCommand.RunAsync passes to ExecuteInTransactionAsync: the audit entry is saved first, in the same transaction, so the notifications can name its id.",
        ["InventorySync.cs:AddAsync"] = "Test seam, never called by the job: a scan outside a run, inserted on every call.",
        ["InventoryRepositories.cs:DeleteNotSeenAsync"] = "Called only inside the operation of InventorySync.CompleteAsync.",
        ["InventoryRepositories.cs:DeleteGroupAsync"] = "Called only inside the operation of InventorySync.RemoveUnconfiguredGroupsAsync.",
        ["InventoryRepositories.cs:DeleteExpiredAsync"] = "Retention, scans and runs: a repeat finds nothing more to delete and reports 0.",
        ["JobLeaseRepository.cs:TryTakeAsync"] = "Conditional UPDATE: a repeat matches the same owner and sets the same expiry.",
        ["JobLeaseRepository.cs:TryExtendAsync"] = "Conditional UPDATE: a repeat matches the same owner and sets the same expiry.",
        ["JobLeases.cs:TryAcquireAsync"] = "Insert on the natural key JobLeases.Name: the repeat's DuplicateKey takes the lease again as the same owner.",
        ["UserRegistration.cs:RegisterAsync"] = "Insert on the natural key Users.ObjectId: the repeat's DuplicateKey re-reads the row.",
        ["UserRegistration.cs:RecordRolesAsync"] = "Roles at sign-in: the repeat's stale Version is a conflict, and the method's own loop reads the user again and finds the roles stored.",
        ["NotificationRepository.cs:MarkReadAsync"] = "Conditional UPDATE of the row unread or read at the same time, to that time: a repeat changes nothing and counts the row its first run marked.",
        ["NotificationRepository.cs:MarkAllReadAsync"] = "Conditional UPDATE of rows up to the same id, unread or read at the same time, to that time: a repeat changes nothing and counts the rows its first run marked.",
        ["NotificationRepository.cs:DeleteExpiredAsync"] = "Retention, bounded by the batch's highest id read first: a repeat re-checks the same rows, finds nothing more and reports 0.",
        ["UserSessions.cs:RevokeOnceAsync"] = "A stamp: the repeat's stale Version is a conflict, and RevokeAllAsync reads the user again and stamps a time never earlier.",
        ["ChangeFeedIngestion.cs:RecordAsync"] = "Insert on the event's source and id: the repeat's DuplicateKey counts as already recorded.",
        ["ConversationRepository.cs:DeleteExpiredAsync"] = "Transcript retention: the procedure deletes one conversation in its own transaction, so a repeat finds it gone and reports 0.",
        ["ConversationRepository.cs:RequestStopAsync"] = "Stop: conditional UPDATE of an active turn not yet asked to stop; a repeat finds CancelRequested set and changes nothing.",
        ["AgentTurnClaims.cs:ClaimInTransactionAsync"] = "Called only inside the claim's operation: a new prompt version saved by its natural key in the same transaction, which a re-run finds.",
        ["AgentTurnRepository.cs:MarkPromptVersionClaimedAsync"] = "Called only inside the claim's operation; moves LastClaimUtc forward only, so a repeat changes nothing.",
        ["AgentTurnRepository.cs:RetireConversationsAsync"] = "Called only inside the claim's operation; a repeat finds those conversations ReadOnly already.",
        ["AgentTurnRepository.cs:EndAsync"] = "Called only inside the claim's operation and the review sweep's, to interrupt, abandon or fail turns; a repeat finds them ended already.",
        ["AgentTurnRepository.cs:TryTakeAsync"] = "Called only inside the claim's operation, whose re-run first finds the turn its claim key took.",
        ["AgentTurnRepository.cs:TryTakeReviewAsync"] = "Called only inside the claim's operation, whose re-run first finds the turn its claim key took.",
        ["ReviewStepEnds.cs:EnqueueAsync"] = "Called only from RecordAsync, in the same operation: the next step's turn is saved first so its start row can name it.",
        ["ReviewStepEnds.cs:WriteEntryAsync"] = "Called only from RecordAsync, EnqueueAsync and BeginAsync, in the operation that ends a turn or starts the chain: one ledger row per save, because the append-only ledger refuses EF's MERGE; a re-run returns before writing anything.",
        ["SubmitChecks.cs:StartInTransactionAsync"] = "Called only inside the chain start's operation, whose re-run first finds the chain by its creation key and returns it.",
        ["SubmitCheckGate.cs:DemandReadyAsync"] = "Called only inside Submit's step, whose re-run first finds Submit's own ledger entry by its key and returns; its rows commit with that entry.",
        ["ReviewRepository.cs:TryCountChainStartAsync"] = "Called only inside the chain start's operation: an insert on the natural key (UserId, Day) when missing, and one conditional UPDATE; a re-run finds the chain first and counts nothing.",
        ["AgentTurnRepository.cs:FenceAsync"] = "Called only inside the tool-call operations of AgentToolResults, whose re-run first finds the answer it stored; a repeat raises Version once more.",
        ["AgentTurnRepository.cs:CountToolCallAsync"] = "Called only inside step 7's operation, and only while the call has no start row; the re-run finds the start and counts nothing more.",
        ["AgentToolResults.cs:AppendIfAnsweredAsync"] = "Called only inside an operation of AgentToolResults; looks for the ToolResults message first, and its unique (ConversationId, ForAssistantSequence) key refuses a second.",
        ["AgentToolResults.cs:ClosePendingAsync"] = "Called only inside the finish's and the claim's operations; a re-run finds the results it stored and the ToolResults message, and adds nothing.",
        ["AgentTurnRepository.cs:RenewForModelCallAsync"] = "Called only inside reserve's operation; counts a model call by its sequence, so a repeat counts nothing more and renews to the same expiry.",
        ["AgentTurnRepository.cs:RenewLeaseAsync"] = "Heartbeat: conditional UPDATE of a Running turn whose lease the owner still holds, to the same expiry; a repeat raises Version once more, which only a finish prepared before it notices, and that finish reads the turn again.",
    };

    [TestMethod]
    public void EveryWriteOutsideAnOperationIsReviewedAndListed()
    {
        var sources = ProductionSources();

        var found = sources.SelectMany(file => LoneWrites(file.Key, file.Value)).ToHashSet(StringComparer.Ordinal);

        Assert.IsTrue(sources.Any(file => file.Key == "EfUnitOfWork.cs"), "The production sources were not found.");
        string[] unreviewed = [.. found.Where(write => !Reviewed.ContainsKey(write)).Order(StringComparer.Ordinal)];
        string[] stale = [.. Reviewed.Keys.Where(write => !found.Contains(write)).Order(StringComparer.Ordinal)];
        Assert.IsEmpty(unreviewed, $"A save or bulk statement outside ExecuteInTransactionAsync is retried alone; review it and list why its repeat is harmless: {string.Join("; ", unreviewed)}.");
        Assert.IsEmpty(stale, $"Listed but no longer found: {string.Join("; ", stale)}.");
    }

    [TestMethod]
    [DataRow("public Task RunAsync() => unitOfWork.ExecuteInTransactionAsync(async ct => { repository.Add(row); await unitOfWork.SaveAsync(ct); }, default);")]
    [DataRow("public Task RunAsync() => Refused(() => unitOfWork.ExecuteInTransactionAsync(async ct => await db.Set<R>().ExecuteDeleteAsync(ct), default));")]
    [DataRow("public Task SaveChangesAsync(bool accept) => base.SaveChangesAsync(accept);")]
    public void TheCheckAcceptsAWriteInsideAnOperation(string members) =>
        Assert.IsEmpty(LoneWrites("Service.cs", InClass(members)).ToArray());

    [TestMethod]
    [DataRow("public async Task AddAsync() { repository.Add(row); await unitOfWork.SaveAsync(default); }", "Service.cs:AddAsync")]
    [DataRow("public Task<int> DeleteAsync() => db.Set<R>().Where(r => r.Old).ExecuteDeleteAsync(default);", "Service.cs:DeleteAsync")]
    [DataRow("public Task RunAsync() => strategy.ExecuteAsync(async ct => await unitOfWork.SaveAsync(ct));", "Service.cs:RunAsync")]
    [DataRow("public async Task RunAsync() { async Task Lone() => await db.Database.ExecuteSqlRawAsync(\"DELETE\"); await Lone(); }", "Service.cs:Lone")]
    public void TheCheckFindsAWriteOutsideAnOperation(string members, string expected) =>
        Assert.AreEqual(expected, string.Join("; ", LoneWrites("Service.cs", InClass(members))));

    private static IEnumerable<string> LoneWrites(string file, string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => CalledName(call) is { } name && WriteMethods.Contains(name, StringComparer.Ordinal))
            .Where(call => call.Expression is not MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax })
            .Where(call => !call.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().Any(IsOperationOfATransaction))
            .Select(call => $"{file}:{MemberOf(call)}")
            .Distinct(StringComparer.Ordinal);

    private static bool IsOperationOfATransaction(AnonymousFunctionExpressionSyntax function) =>
        function.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } }
        && CalledName(invocation) == "ExecuteInTransactionAsync";

    private static string MemberOf(InvocationExpressionSyntax call) =>
        call.Ancestors().Select(node => node switch
        {
            LocalFunctionStatementSyntax local => local.Identifier.ValueText,
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            _ => null,
        }).FirstOrDefault(name => name is not null) ?? "(no member)";

    private static string? CalledName(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        IdentifierNameSyntax name => name.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        _ => null,
    };

    private static string InClass(string members) => $"internal sealed class Service {{ {members} }}";

    private static List<KeyValuePair<string, string>> ProductionSources()
    {
        var root = UiSources.RepositoryRoot();
        var separator = Path.DirectorySeparatorChar;
        return [.. ((string[])["src", "hosts"])
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal)
                && !path.Contains($"{separator}Migrations{separator}", StringComparison.Ordinal))
            .Select(path => KeyValuePair.Create(Path.GetFileName(path), File.ReadAllText(path)))];
    }
}
