using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// DOP-213: Create asks Azure about a storage name before it writes anything.
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    [DataRow(NameCheckOutcome.InUse, ChangeRequestErrorCodes.NameInUse)]
    [DataRow(NameCheckOutcome.NotChecked, ChangeRequestErrorCodes.NameNotChecked)]
    public async Task ACreateOnANameAzureHasOrCouldNotCheckWritesNoRequestVersionOrAuditRow(NameCheckOutcome outcome, string code)
    {
        _names.Answer = new NameCheckResult(outcome, outcome == NameCheckOutcome.NotChecked ? NameCheckFailureCodes.NoAnswer : null);
        var auditBefore = await AuditCountAsync();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => CreateAsync(Guid.NewGuid()));

        Assert.AreEqual(code, error.Code);
        Assert.AreEqual(
            "0|0",
            await InScopeAsync<PlatformDbContext, string>(async db =>
                $"{await db.Set<ChangeRequest>().CountAsync(TestContext.CancellationToken)}|{await db.Set<ChangeRequestVersion>().CountAsync(TestContext.CancellationToken)}"));
        Assert.AreEqual(auditBefore, await AuditCountAsync());
        Assert.AreEqual((GlobalNameKind.StorageAccount, ResourceGroupScope.Create(Subscription, "rg-billing-dev"), "stbilling01"), Assert.ContainsSingle(_names.Calls));
    }

    private sealed class ScriptedNameCheck : IAzureNameCheck
    {
        public NameCheckResult Answer { get; set; } = NameCheckResult.Available;

        public List<(GlobalNameKind Kind, ResourceGroupScope Scope, string Name)> Calls { get; } = [];

        public Task<NameCheckResult> CheckAsync(GlobalNameKind kind, ResourceGroupScope scope, string name, CancellationToken cancellationToken)
        {
            Calls.Add((kind, scope, name));
            return Task.FromResult(Answer);
        }
    }
}
