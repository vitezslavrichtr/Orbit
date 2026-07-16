using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ActivityLog",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EventType = table.Column<int>(type: "INTEGER", nullable: false),
                    Message = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ActivityLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Blacklist",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SkinNameOrAssetId = table.Column<string>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: true),
                    AddedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Blacklist", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PriceHistory",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SkinName = table.Column<string>(type: "TEXT", nullable: false),
                    Wear = table.Column<int>(type: "INTEGER", nullable: false),
                    MedianPrice = table.Column<decimal>(type: "TEXT", nullable: false),
                    RecentSalePrice = table.Column<decimal>(type: "TEXT", nullable: true),
                    SampleSize = table.Column<int>(type: "INTEGER", nullable: false),
                    SourcesCsv = table.Column<string>(type: "TEXT", nullable: false),
                    LastUpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceHistory", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Purchases",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AssetId = table.Column<string>(type: "TEXT", nullable: false),
                    Marketplace = table.Column<int>(type: "INTEGER", nullable: false),
                    SkinName = table.Column<string>(type: "TEXT", nullable: false),
                    PurchasePrice = table.Column<decimal>(type: "TEXT", nullable: false),
                    EstimatedSellPrice = table.Column<decimal>(type: "TEXT", nullable: false),
                    ExpectedProfit = table.Column<decimal>(type: "TEXT", nullable: false),
                    ExpectedProfitPercent = table.Column<decimal>(type: "TEXT", nullable: false),
                    TradeMode = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Purchases", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScanSnapshots",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Marketplace = table.Column<int>(type: "INTEGER", nullable: false),
                    AssetId = table.Column<string>(type: "TEXT", nullable: false),
                    SkinName = table.Column<string>(type: "TEXT", nullable: false),
                    Wear = table.Column<int>(type: "INTEGER", nullable: false),
                    Float = table.Column<double>(type: "REAL", nullable: true),
                    StatTrak = table.Column<bool>(type: "INTEGER", nullable: false),
                    Souvenir = table.Column<bool>(type: "INTEGER", nullable: false),
                    ListedPrice = table.Column<decimal>(type: "TEXT", nullable: false),
                    Currency = table.Column<string>(type: "TEXT", nullable: false),
                    EstimatedSellPrice = table.Column<decimal>(type: "TEXT", nullable: false),
                    SellingFees = table.Column<decimal>(type: "TEXT", nullable: false),
                    Profit = table.Column<decimal>(type: "TEXT", nullable: false),
                    ProfitPercent = table.Column<decimal>(type: "TEXT", nullable: false),
                    LiquiditySampleSize = table.Column<int>(type: "INTEGER", nullable: false),
                    ScanTimeUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScanSnapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Settings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Settings", x => x.Key);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ActivityLog_TimestampUtc",
                table: "ActivityLog",
                column: "TimestampUtc");

            migrationBuilder.CreateIndex(
                name: "IX_PriceHistory_SkinName_Wear",
                table: "PriceHistory",
                columns: new[] { "SkinName", "Wear" });

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_AssetId",
                table: "Purchases",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_ScanSnapshots_ScanTimeUtc",
                table: "ScanSnapshots",
                column: "ScanTimeUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ActivityLog");

            migrationBuilder.DropTable(
                name: "Blacklist");

            migrationBuilder.DropTable(
                name: "PriceHistory");

            migrationBuilder.DropTable(
                name: "Purchases");

            migrationBuilder.DropTable(
                name: "ScanSnapshots");

            migrationBuilder.DropTable(
                name: "Settings");
        }
    }
}
