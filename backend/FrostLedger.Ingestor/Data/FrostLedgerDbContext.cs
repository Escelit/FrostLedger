using Microsoft.EntityFrameworkCore;

namespace FrostLedger.Ingestor.Data;

/// <summary>
/// EF Core PostgreSQL DbContext for FrostLedger off-chain readings,
/// shipment configs, committed Merkle batch metadata, custody legs, breaches,
/// and registered IoT device public keys.
/// </summary>
public sealed class FrostLedgerDbContext : DbContext
{
    public FrostLedgerDbContext(DbContextOptions<FrostLedgerDbContext> options)
        : base(options)
    {
    }

    public DbSet<ShipmentEntity> Shipments => Set<ShipmentEntity>();
    public DbSet<SensorReadingEntity> SensorReadings => Set<SensorReadingEntity>();
    public DbSet<CommittedBatchEntity> CommittedBatches => Set<CommittedBatchEntity>();
    public DbSet<CustodyLegEntity> CustodyLegs => Set<CustodyLegEntity>();
    public DbSet<BreachEntity> Breaches => Set<BreachEntity>();
    public DbSet<DeviceKeyEntity> DeviceKeys => Set<DeviceKeyEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ShipmentEntity>(e =>
        {
            e.ToTable("shipments");
            e.HasKey(x => x.ShipmentId);
            e.Property(x => x.ShipmentId).HasMaxLength(128);
            e.Property(x => x.ProductHash).HasMaxLength(128).IsRequired();
            e.Property(x => x.Manufacturer).HasMaxLength(128).IsRequired();
            e.Property(x => x.CurrentCustodian).HasMaxLength(128).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.Property(x => x.TransactionHash).HasMaxLength(128).IsRequired();
        });

        modelBuilder.Entity<SensorReadingEntity>(e =>
        {
            e.ToTable("sensor_readings");
            e.HasKey(x => x.ReadingId);
            e.Property(x => x.BatchId).HasMaxLength(128).IsRequired();
            e.Property(x => x.ShipmentId).HasMaxLength(128).IsRequired();
            e.Property(x => x.LegId).HasMaxLength(128).IsRequired();
            e.Property(x => x.DeviceId).HasMaxLength(128).IsRequired();
            e.Property(x => x.DeviceSignatureBase64).HasMaxLength(512).IsRequired();
            e.HasIndex(x => x.BatchId);
            e.HasIndex(x => new { x.ShipmentId, x.Timestamp });
        });

        modelBuilder.Entity<CommittedBatchEntity>(e =>
        {
            e.ToTable("committed_batches");
            e.HasKey(x => x.BatchId);
            e.Property(x => x.BatchId).HasMaxLength(128);
            e.Property(x => x.ShipmentId).HasMaxLength(128).IsRequired();
            e.Property(x => x.LegId).HasMaxLength(128).IsRequired();
            e.Property(x => x.MerkleRootHex).HasMaxLength(128).IsRequired();
            e.Property(x => x.TransactionHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.ShipmentId);
        });

        modelBuilder.Entity<CustodyLegEntity>(e =>
        {
            e.ToTable("custody_legs");
            e.HasKey(x => x.HandoffId);
            e.Property(x => x.HandoffId).HasMaxLength(128);
            e.Property(x => x.ShipmentId).HasMaxLength(128).IsRequired();
            e.Property(x => x.From).HasMaxLength(128).IsRequired();
            e.Property(x => x.To).HasMaxLength(128).IsRequired();
            e.Property(x => x.ConditionRoot).HasMaxLength(128).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.ShipmentId);
        });

        modelBuilder.Entity<BreachEntity>(e =>
        {
            e.ToTable("breaches");
            e.HasKey(x => x.BreachId);
            e.Property(x => x.ShipmentId).HasMaxLength(128).IsRequired();
            e.Property(x => x.LegId).HasMaxLength(128).IsRequired();
            e.Property(x => x.BreachType).HasMaxLength(64).IsRequired();
            e.Property(x => x.EvidenceHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.ShipmentId);
        });

        modelBuilder.Entity<DeviceKeyEntity>(e =>
        {
            e.ToTable("device_keys");
            e.HasKey(x => x.DeviceId);
            e.Property(x => x.DeviceId).HasMaxLength(128);
            e.Property(x => x.PublicKeyBase64).HasMaxLength(256).IsRequired();
        });
    }
}

public sealed class ShipmentEntity
{
    public string ShipmentId { get; set; } = string.Empty;
    public string ProductHash { get; set; } = string.Empty;
    public string Manufacturer { get; set; } = string.Empty;
    public string CurrentCustodian { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public double TempMinCelsius { get; set; }
    public double TempMaxCelsius { get; set; }
    public double HumidityMaxPercent { get; set; }
    public double MktActivationEnergyKJ { get; set; } = 83.14;
    public int MaxReadingGapSeconds { get; set; } = 600;
    public int BreachCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string TransactionHash { get; set; } = string.Empty;
}

public sealed class SensorReadingEntity
{
    public Guid ReadingId { get; set; }
    public string BatchId { get; set; } = string.Empty;
    public string ShipmentId { get; set; } = string.Empty;
    public string LegId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; }
    public double TemperatureCelsius { get; set; }
    public double HumidityPercent { get; set; }
    public string DeviceSignatureBase64 { get; set; } = string.Empty;
}

public sealed class CommittedBatchEntity
{
    public string BatchId { get; set; } = string.Empty;
    public string ShipmentId { get; set; } = string.Empty;
    public string LegId { get; set; } = string.Empty;
    public string MerkleRootHex { get; set; } = string.Empty;
    public uint ReadingCount { get; set; }
    public int MinTempDeciDegrees { get; set; }
    public int MaxTempDeciDegrees { get; set; }
    public ulong PeriodStart { get; set; }
    public ulong PeriodEnd { get; set; }
    public bool AnomalyFlagged { get; set; }
    public string TransactionHash { get; set; } = string.Empty;
}

public sealed class CustodyLegEntity
{
    public string HandoffId { get; set; } = string.Empty;
    public string ShipmentId { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public string ConditionRoot { get; set; } = string.Empty;
    public DateTimeOffset InitiatedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public string Status { get; set; } = string.Empty;
}

public sealed class BreachEntity
{
    public Guid BreachId { get; set; }
    public string ShipmentId { get; set; } = string.Empty;
    public string LegId { get; set; } = string.Empty;
    public string BreachType { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public double MaxDeviation { get; set; }
    public string EvidenceHash { get; set; } = string.Empty;
    public double ConfidenceScore { get; set; }
}

public sealed class DeviceKeyEntity
{
    public string DeviceId { get; set; } = string.Empty;
    public string PublicKeyBase64 { get; set; } = string.Empty;
    public DateTimeOffset RegisteredAt { get; set; }
}
