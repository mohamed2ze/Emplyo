using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Emplyo.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RoadmapFeatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "MaxCarryOverDays",
                table: "LeaveTypes",
                type: "decimal(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "ProrateFirstYear",
                table: "LeaveTypes",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "DayPortion",
                table: "LeaveRequests",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DaySession",
                table: "LeaveRequests",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Preserve existing half-day requests: HalfDay = 50 in LeaveDayPortion.
            migrationBuilder.Sql("UPDATE [LeaveRequests] SET [DayPortion] = 50 WHERE [IsHalfDay] = 1;");

            migrationBuilder.DropColumn(
                name: "IsHalfDay",
                table: "LeaveRequests");

            migrationBuilder.AddColumn<decimal>(
                name: "CarriedOverDays",
                table: "LeaveBalances",
                type: "decimal(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "CarriedOverFromYear",
                table: "LeaveBalances",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EmailQueuedAtUtc",
                table: "Announcements",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Announcements",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EmailOutboxMessages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ToEmail = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    HtmlBody = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ProcessedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailOutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmailOutboxMessages_Status_NextAttemptAtUtc",
                table: "EmailOutboxMessages",
                columns: new[] { "Status", "NextAttemptAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmailOutboxMessages");

            migrationBuilder.DropColumn(
                name: "MaxCarryOverDays",
                table: "LeaveTypes");

            migrationBuilder.DropColumn(
                name: "ProrateFirstYear",
                table: "LeaveTypes");

            migrationBuilder.AddColumn<bool>(
                name: "IsHalfDay",
                table: "LeaveRequests",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("UPDATE [LeaveRequests] SET [IsHalfDay] = 1 WHERE [DayPortion] = 50;");

            migrationBuilder.DropColumn(
                name: "DayPortion",
                table: "LeaveRequests");

            migrationBuilder.DropColumn(
                name: "DaySession",
                table: "LeaveRequests");

            migrationBuilder.DropColumn(
                name: "CarriedOverDays",
                table: "LeaveBalances");

            migrationBuilder.DropColumn(
                name: "CarriedOverFromYear",
                table: "LeaveBalances");

            migrationBuilder.DropColumn(
                name: "EmailQueuedAtUtc",
                table: "Announcements");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Announcements");
        }
    }
}
