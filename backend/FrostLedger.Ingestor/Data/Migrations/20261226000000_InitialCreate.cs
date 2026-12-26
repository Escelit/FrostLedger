using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FrostLedger.Ingestor.Data.Migrations;

[DbContext(typeof(FrostLedgerDbContext))]
[Migration("20261226000000_InitialCreate")]
public partial class InitialCreate : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "shipments",
            columns: table => new
            {
                ShipmentId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ProductHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                Manufacturer = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                CurrentCustodian = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                TempMinCelsius = table.Column<double>(type: "double precision", nullable: false),
                TempMaxCelsius = table.Column<double>(type: "double precision", nullable: false),
                HumidityMaxPercent = table.Column<double>(type: "double precision", nullable: false),
                MktActivationEnergyKJ = table.Column<double>(type: "double precision", nullable: false),
                MaxReadingGapSeconds = table.Column<int>(type: "integer", nullable: false),
                BreachCount = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                TransactionHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_shipments", x => x.ShipmentId);
            });

        migrationBuilder.CreateTable(
            name: "sensor_readings",
            columns: table => new
            {
                ReadingId = table.Column<Guid>(type: "uuid", nullable: false),
                BatchId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ShipmentId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                LegId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                DeviceId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                TemperatureCelsius = table.Column<double>(type: "double precision", nullable: false),
                HumidityPercent = table.Column<double>(type: "double precision", nullable: false),
                DeviceSignatureBase64 = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sensor_readings", x => x.ReadingId);
            });

        migrationBuilder.CreateTable(
            name: "committed_batches",
            columns: table => new
            {
                BatchId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ShipmentId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                LegId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                MerkleRootHex = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ReadingCount = table.Column<long>(type: "bigint", nullable: false),
                MinTempDeciDegrees = table.Column<int>(type: "integer", nullable: false),
                MaxTempDeciDegrees = table.Column<int>(type: "integer", nullable: false),
                PeriodStart = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                PeriodEnd = table.Column<decimal>(type: "numeric(20,0)", nullable: false),
                AnomalyFlagged = table.Column<bool>(type: "boolean", nullable: false),
                TransactionHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_committed_batches", x => x.BatchId);
            });

        migrationBuilder.CreateTable(
            name: "custody_legs",
            columns: table => new
            {
                HandoffId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ShipmentId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                From = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                To = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ConditionRoot = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                InitiatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_custody_legs", x => x.HandoffId);
            });

        migrationBuilder.CreateTable(
            name: "breaches",
            columns: table => new
            {
                BreachId = table.Column<Guid>(type: "uuid", nullable: false),
                ShipmentId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                LegId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                BreachType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                MaxDeviation = table.Column<double>(type: "double precision", nullable: false),
                EvidenceHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                ConfidenceScore = table.Column<double>(type: "double precision", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_breaches", x => x.BreachId);
            });

        migrationBuilder.CreateTable(
            name: "device_keys",
            columns: table => new
            {
                DeviceId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                PublicKeyBase64 = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                RegisteredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_device_keys", x => x.DeviceId);
            });

        migrationBuilder.CreateIndex(name: "IX_sensor_readings_BatchId", table: "sensor_readings", column: "BatchId");
        migrationBuilder.CreateIndex(name: "IX_sensor_readings_ShipmentId_Timestamp", table: "sensor_readings", columns: new[] { "ShipmentId", "Timestamp" });
        migrationBuilder.CreateIndex(name: "IX_committed_batches_ShipmentId", table: "committed_batches", column: "ShipmentId");
        migrationBuilder.CreateIndex(name: "IX_custody_legs_ShipmentId", table: "custody_legs", column: "ShipmentId");
        migrationBuilder.CreateIndex(name: "IX_breaches_ShipmentId", table: "breaches", column: "ShipmentId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "breaches");
        migrationBuilder.DropTable(name: "committed_batches");
        migrationBuilder.DropTable(name: "custody_legs");
        migrationBuilder.DropTable(name: "device_keys");
        migrationBuilder.DropTable(name: "sensor_readings");
        migrationBuilder.DropTable(name: "shipments");
    }
}
