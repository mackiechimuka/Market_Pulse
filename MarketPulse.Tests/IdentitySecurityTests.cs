using MarketPulse.Api.Modules.Identity;
using MarketPulse.Api.Modules.Marketing;
using MarketPulse.Api.Modules.Tenancy;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace MarketPulse.Tests;

public sealed class IdentitySecurityTests
{
    [Fact]
    public void OpaqueTokens_AreRandomAndPersistOnlyAsHashes()
    {
        var first = IdentitySecurity.CreateOpaqueToken();
        var second = IdentitySecurity.CreateOpaqueToken();

        Assert.NotEqual(first, second);
        Assert.Equal(43, first.Length);
        Assert.DoesNotContain('=', first);
        Assert.NotEqual(first, IdentitySecurity.HashToken(first));
        Assert.Equal(64, IdentitySecurity.HashToken(first).Length);
    }

    [Fact]
    public void ClientLink_RejectsNonHttpsOrigins()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Client:BaseUrl"] = "http://localhost:7198"
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() =>
            IdentitySecurity.ClientLink(configuration, "/reset-password"));
    }

    [Fact]
    public async Task CampaignQueryFilter_OnlyReturnsTheResolvedOrganizationsRecords()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var tenant = new TenantContext();
        var options = new DbContextOptionsBuilder<MarketPulseDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new MarketPulseDbContext(options, tenant);
        await db.Database.EnsureCreatedAsync();

        var firstOrganization = new Organization
        {
            Id = Guid.NewGuid(), Name = "First", Slug = "first",
            OwnerUserId = Guid.NewGuid(), IsActive = true
        };
        var secondOrganization = new Organization
        {
            Id = Guid.NewGuid(), Name = "Second", Slug = "second",
            OwnerUserId = Guid.NewGuid(), IsActive = true
        };
        var firstOwner = new User { Id = firstOrganization.OwnerUserId, FullName = "First", Email = "first@example.com" };
        var secondOwner = new User { Id = secondOrganization.OwnerUserId, FullName = "Second", Email = "second@example.com" };
        db.Users.AddRange(firstOwner, secondOwner);
        db.Organizations.AddRange(firstOrganization, secondOrganization);
        db.Campaigns.AddRange(
            new Campaign { Id = Guid.NewGuid(), OrganizationId = firstOrganization.Id, Name = "First campaign" },
            new Campaign { Id = Guid.NewGuid(), OrganizationId = secondOrganization.Id, Name = "Second campaign" });
        await db.SaveChangesAsync();

        Assert.Empty(await db.Campaigns.ToListAsync());
        tenant.SetTenant(firstOrganization.Id, firstOrganization.Slug);
        var campaigns = await db.Campaigns.ToListAsync();

        Assert.Single(campaigns);
        Assert.Equal("First campaign", campaigns[0].Name);
    }
}
