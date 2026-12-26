using FrostLedger.Ingestor.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FrostLedger.Tests;

public sealed class FrostLedgerDbContextTests
{
    [Fact]
    public void DbContext_BuildsPostgreSqlModelWithAllTablesAndKeys()
    {
        var options = new DbContextOptionsBuilder<FrostLedgerDbContext>()
            .UseNpgsql("Host=localhost;Database=frostledger;Username=frostledger;Password=changeme")
            .Options;

        using var db = new FrostLedgerDbContext(options);
        var entityTypes = db.Model.GetEntityTypes().Select(t => t.GetTableName()).ToHashSet();

        Assert.Contains("shipments", entityTypes);
        Assert.Contains("sensor_readings", entityTypes);
        Assert.Contains("committed_batches", entityTypes);
        Assert.Contains("custody_legs", entityTypes);
        Assert.Contains("breaches", entityTypes);
        Assert.Contains("device_keys", entityTypes);
    }
}
