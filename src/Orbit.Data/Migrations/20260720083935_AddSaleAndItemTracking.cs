using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSaleAndItemTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Float",
                table: "Purchases",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SaleFeeRate",
                table: "Purchases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SalePrice",
                table: "Purchases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SoldAtUtc",
                table: "Purchases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Souvenir",
                table: "Purchases",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "StatTrak",
                table: "Purchases",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Wear",
                table: "Purchases",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Float",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "SaleFeeRate",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "SalePrice",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "SoldAtUtc",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "Souvenir",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "StatTrak",
                table: "Purchases");

            migrationBuilder.DropColumn(
                name: "Wear",
                table: "Purchases");
        }
    }
}
