using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WalletFlow.Infrastructure.Persistence;

#nullable disable

namespace WalletFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WalletDbContext))]
[Migration("20261226094000_AddMonthlyReportDeliveryStatusAndRetryTracking")]
public sealed class AddMonthlyReportDeliveryStatusAndRetryTracking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "AttemptCount",
            table: "MonthlyReportDeliveries",
            type: "INTEGER",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LastAttemptAtUtc",
            table: "MonthlyReportDeliveries",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LastError",
            table: "MonthlyReportDeliveries",
            type: "TEXT",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Status",
            table: "MonthlyReportDeliveries",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            defaultValue: "Sent");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AttemptCount",
            table: "MonthlyReportDeliveries");

        migrationBuilder.DropColumn(
            name: "LastAttemptAtUtc",
            table: "MonthlyReportDeliveries");

        migrationBuilder.DropColumn(
            name: "LastError",
            table: "MonthlyReportDeliveries");

        migrationBuilder.DropColumn(
            name: "Status",
            table: "MonthlyReportDeliveries");
    }
}
