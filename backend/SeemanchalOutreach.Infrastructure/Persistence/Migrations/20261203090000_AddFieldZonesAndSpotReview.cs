using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Field mapping: each person's own zone inside an area, and the office's check of marked spots (merge, ok, made into a hoarding or partner).</summary>
    public partial class AddFieldZonesAndSpotReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "ZoneName", schema: "marketing", table: "field_survey_assignees", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "ZoneJson", schema: "marketing", table: "field_survey_assignees", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "ReviewState", schema: "marketing", table: "field_survey_spots", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "ReviewedBy", schema: "marketing", table: "field_survey_spots", type: "text", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "ReviewedAt", schema: "marketing", table: "field_survey_spots", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "MergedIntoId", schema: "marketing", table: "field_survey_spots", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "HoardingId", schema: "marketing", table: "field_survey_spots", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "ContactId", schema: "marketing", table: "field_survey_spots", type: "uuid", nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "ZoneName", schema: "marketing", table: "field_survey_assignees");
            migrationBuilder.DropColumn(name: "ZoneJson", schema: "marketing", table: "field_survey_assignees");
            migrationBuilder.DropColumn(name: "ReviewState", schema: "marketing", table: "field_survey_spots");
            migrationBuilder.DropColumn(name: "ReviewedBy", schema: "marketing", table: "field_survey_spots");
            migrationBuilder.DropColumn(name: "ReviewedAt", schema: "marketing", table: "field_survey_spots");
            migrationBuilder.DropColumn(name: "MergedIntoId", schema: "marketing", table: "field_survey_spots");
            migrationBuilder.DropColumn(name: "HoardingId", schema: "marketing", table: "field_survey_spots");
            migrationBuilder.DropColumn(name: "ContactId", schema: "marketing", table: "field_survey_spots");
        }
    }
}
