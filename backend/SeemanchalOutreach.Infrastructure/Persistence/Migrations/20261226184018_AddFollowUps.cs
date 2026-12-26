using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFollowUps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "FollowUpOn",
                schema: "marketing",
                table: "leads",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FollowUpReason",
                schema: "marketing",
                table: "leads",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "FollowUpSetAt",
                schema: "marketing",
                table: "leads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RecallSentAt",
                schema: "marketing",
                table: "leads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SurgeryStage",
                schema: "marketing",
                table: "leads",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SurgeryStageAt",
                schema: "marketing",
                table: "leads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SurgeryWhat",
                schema: "marketing",
                table: "leads",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FollowUpOn",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "FollowUpReason",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "FollowUpSetAt",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "RecallSentAt",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "SurgeryStage",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "SurgeryStageAt",
                schema: "marketing",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "SurgeryWhat",
                schema: "marketing",
                table: "leads");
        }
    }
}
