using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Field mapping: the office's cover plan for each area (cover next, planned, covered, cover again on) and a note.</summary>
    public partial class AddFieldCoverPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "CoverState", schema: "marketing", table: "field_surveys", type: "text", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "CoveredAt", schema: "marketing", table: "field_surveys", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<string>(name: "CoveredBy", schema: "marketing", table: "field_surveys", type: "text", nullable: true);
            migrationBuilder.AddColumn<DateOnly>(name: "NextCoverOn", schema: "marketing", table: "field_surveys", type: "date", nullable: true);
            migrationBuilder.AddColumn<string>(name: "PlanNote", schema: "marketing", table: "field_surveys", type: "text", nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "CoverState", schema: "marketing", table: "field_surveys");
            migrationBuilder.DropColumn(name: "CoveredAt", schema: "marketing", table: "field_surveys");
            migrationBuilder.DropColumn(name: "CoveredBy", schema: "marketing", table: "field_surveys");
            migrationBuilder.DropColumn(name: "NextCoverOn", schema: "marketing", table: "field_surveys");
            migrationBuilder.DropColumn(name: "PlanNote", schema: "marketing", table: "field_surveys");
        }
    }
}
