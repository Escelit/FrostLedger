using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

#nullable enable

namespace FrostLedger.Ingestor.Data.Migrations;

[DbContext(typeof(FrostLedgerDbContext))]
partial class FrostLedgerDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "9.0.4");

        modelBuilder.Entity("FrostLedger.Ingestor.Data.BreachEntity", b =>
        {
            b.Property<Guid>("BreachId").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<string>("BreachType").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)");
            b.Property<double>("ConfidenceScore").HasColumnType("double precision");
            b.Property<DateTimeOffset>("EndedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("EvidenceHash").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("LegId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<double>("MaxDeviation").HasColumnType("double precision");
            b.Property<string>("ShipmentId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<DateTimeOffset>("StartedAt").HasColumnType("timestamp with time zone");
            b.HasKey("BreachId");
            b.HasIndex("ShipmentId");
            b.ToTable("breaches", (string?)null);
        });

        modelBuilder.Entity("FrostLedger.Ingestor.Data.CommittedBatchEntity", b =>
        {
            b.Property<string>("BatchId").HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<bool>("AnomalyFlagged").HasColumnType("boolean");
            b.Property<string>("LegId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<int>("MaxTempDeciDegrees").HasColumnType("integer");
            b.Property<string>("MerkleRootHex").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<int>("MinTempDeciDegrees").HasColumnType("integer");
            b.Property<decimal>("PeriodEnd").HasColumnType("numeric(20,0)");
            b.Property<decimal>("PeriodStart").HasColumnType("numeric(20,0)");
            b.Property<long>("ReadingCount").HasColumnType("bigint");
            b.Property<string>("ShipmentId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("TransactionHash").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.HasKey("BatchId");
            b.HasIndex("ShipmentId");
            b.ToTable("committed_batches", (string?)null);
        });

        modelBuilder.Entity("FrostLedger.Ingestor.Data.CustodyLegEntity", b =>
        {
            b.Property<string>("HandoffId").HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<DateTimeOffset?>("AcceptedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("ConditionRoot").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("From").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<DateTimeOffset>("InitiatedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("ShipmentId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("Status").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)");
            b.Property<string>("To").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.HasKey("HandoffId");
            b.HasIndex("ShipmentId");
            b.ToTable("custody_legs", (string?)null);
        });

        modelBuilder.Entity("FrostLedger.Ingestor.Data.DeviceKeyEntity", b =>
        {
            b.Property<string>("DeviceId").HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("PublicKeyBase64").IsRequired().HasMaxLength(256).HasColumnType("character varying(256)");
            b.Property<DateTimeOffset>("RegisteredAt").HasColumnType("timestamp with time zone");
            b.HasKey("DeviceId");
            b.ToTable("device_keys", (string?)null);
        });

        modelBuilder.Entity("FrostLedger.Ingestor.Data.SensorReadingEntity", b =>
        {
            b.Property<Guid>("ReadingId").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<string>("BatchId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("DeviceId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("DeviceSignatureBase64").IsRequired().HasMaxLength(512).HasColumnType("character varying(512)");
            b.Property<double>("HumidityPercent").HasColumnType("double precision");
            b.Property<string>("LegId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("ShipmentId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<double>("TemperatureCelsius").HasColumnType("double precision");
            b.Property<DateTimeOffset>("Timestamp").HasColumnType("timestamp with time zone");
            b.HasKey("ReadingId");
            b.HasIndex("BatchId");
            b.HasIndex("ShipmentId", "Timestamp");
            b.ToTable("sensor_readings", (string?)null);
        });

        modelBuilder.Entity("FrostLedger.Ingestor.Data.ShipmentEntity", b =>
        {
            b.Property<string>("ShipmentId").HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<int>("BreachCount").HasColumnType("integer");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<string>("CurrentCustodian").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<double>("HumidityMaxPercent").HasColumnType("double precision");
            b.Property<string>("Manufacturer").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<int>("MaxReadingGapSeconds").HasColumnType("integer");
            b.Property<double>("MktActivationEnergyKJ").HasColumnType("double precision");
            b.Property<string>("ProductHash").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("Status").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)");
            b.Property<double>("TempMaxCelsius").HasColumnType("double precision");
            b.Property<double>("TempMinCelsius").HasColumnType("double precision");
            b.Property<string>("TransactionHash").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)");
            b.HasKey("ShipmentId");
            b.ToTable("shipments", (string?)null);
        });
    }
}
