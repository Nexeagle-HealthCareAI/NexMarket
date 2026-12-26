using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlansMfaBreachesAbha : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Plan",
                schema: "marketing",
                table: "organisations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TrialEndsAt",
                schema: "marketing",
                table: "organisations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AbhaAddress",
                schema: "marketing",
                table: "leads",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AbhaConsentAt",
                schema: "marketing",
                table: "leads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AbhaNumber",
                schema: "marketing",
                table: "leads",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Language",
                schema: "marketing",
                table: "agents",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MfaBackupHashes",
                schema: "marketing",
                table: "agents",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MfaEnabledAt",
                schema: "marketing",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MfaSecret",
                schema: "marketing",
                table: "agents",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "breach_cases",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    FoundAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FoundBy = table.Column<string>(type: "text", nullable: true),
                    What = table.Column<string>(type: "text", nullable: true),
                    DataInvolved = table.Column<string>(type: "text", nullable: true),
                    PeopleAffected = table.Column<int>(type: "integer", nullable: true),
                    LikelyHarm = table.Column<string>(type: "text", nullable: true),
                    Where = table.Column<string>(type: "text", nullable: true),
                    Cause = table.Column<string>(type: "text", nullable: true),
                    Measures = table.Column<string>(type: "text", nullable: true),
                    Responsible = table.Column<string>(type: "text", nullable: true),
                    Prevention = table.Column<string>(type: "text", nullable: true),
                    PeopleToldHow = table.Column<string>(type: "text", nullable: true),
                    Lessons = table.Column<string>(type: "text", nullable: true),
                    ContainedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BoardFirstAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PeopleToldAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BoardFullAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OpenedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_breach_cases", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_breach_cases_FoundAt",
                schema: "marketing",
                table: "breach_cases",
                column: "FoundAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "breach_cases",
                schema: "marketing");

            migrationBuilder.DropColumn(
                name: "Plan",
                schema: "marketing",
                table: "organisations");

            migrationBuilder.DropColumn(
                name: "TrialEndsAt",
                schema: "marketing",
                table: "organisations");

            migrationBuilder.DropColumn(
                name: "AbhaAddress",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "AbhaConsentAt",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "AbhaNumber",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "Language",
                schema: "marketing",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "MfaBackupHashes",
                schema: "marketing",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "MfaEnabledAt",
                schema: "marketing",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "MfaSecret",
                schema: "marketing",
                table: "agents");
        }
    }
}
