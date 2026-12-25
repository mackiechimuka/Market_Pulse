using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MarketPulse.Api.Modules.Tenancy;

public sealed class MarketPulseDbContextFactory : IDesignTimeDbContextFactory<MarketPulseDbContext>
{
    public MarketPulseDbContext CreateDbContext(string[] args)
    {
        // Design-time commands use isolated memory by default. Database migrations
        // require an explicit connection so tooling cannot modify a developer DB
        // by accident.
        var connectionString =
            Environment.GetEnvironmentVariable("MARKETPULSE_MIGRATION_CONNECTION")
            ?? "Data Source=:memory:";
        var options = new DbContextOptionsBuilder<MarketPulseDbContext>()
            .UseSqlite(connectionString)
            .Options;
        return new MarketPulseDbContext(options, new TenantContext());
    }
}
