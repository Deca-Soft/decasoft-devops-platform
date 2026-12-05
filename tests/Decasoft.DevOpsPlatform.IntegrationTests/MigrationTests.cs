using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Compares the model with the last migration's snapshot; no database is opened, so it runs in CI
// (https://learn.microsoft.com/ef/core/managing-schemas/migrations/managing#checking-for-pending-model-changes).
[TestClass]
public sealed class MigrationTests
{
    [TestMethod]
    public void EveryModelChangeHasAMigration()
    {
        using var context = new PlatformDbContextDesignTimeFactory().CreateDbContext([]);

        Assert.IsFalse(
            context.Database.HasPendingModelChanges(),
            "The EF model differs from the last migration: add one with the command in CLAUDE.md (\"Add a migration\").");
    }
}
