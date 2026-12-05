using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

/// <summary>
/// Used only by the EF tools (<c>dotnet ef migrations add</c>), so migrations live in Persistence without a
/// startup project (https://learn.microsoft.com/ef/core/cli/dbcontext-creation#from-a-design-time-factory).
/// Adding a migration doesn't connect; applying one is done by a script or bundle, never at app start (docs/18).
/// </summary>
internal sealed class PlatformDbContextDesignTimeFactory : IDesignTimeDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseAzureSql("Server=design-time-only;Database=DecasoftDevOpsPlatformDb")
            .Options;
        return new PlatformDbContext(options, new DesignTimeUser(), TimeProvider.System);
    }

    private sealed class DesignTimeUser : ICurrentUser
    {
        public int UserId => throw new InvalidOperationException("No user at design time.");

        public Guid ObjectId => throw new InvalidOperationException("No user at design time.");

        public IReadOnlyList<string> Roles => throw new InvalidOperationException("No user at design time.");
    }
}
