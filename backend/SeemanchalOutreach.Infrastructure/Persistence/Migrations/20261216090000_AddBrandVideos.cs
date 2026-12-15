using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Brand Studio → Videos: clips shot on a phone, edited by Claude and approved by the doctor before they go out.</summary>
    public partial class AddBrandVideos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "brand_videos",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ApprovedBy = table.Column<string>(type: "text", nullable: true),
                    ApprovedVersion = table.Column<int>(type: "integer", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    ChunksIn = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedByName = table.Column<string>(type: "text", nullable: true),
                    Error = table.Column<string>(type: "text", nullable: true),
                    FeedbackJson = table.Column<string>(type: "text", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Lang = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    PlanJson = table.Column<string>(type: "text", nullable: true),
                    PlanVersion = table.Column<int>(type: "integer", nullable: false),
                    Platforms = table.Column<string>(type: "text", nullable: true),
                    PostTextJson = table.Column<string>(type: "text", nullable: true),
                    PostedJson = table.Column<string>(type: "text", nullable: true),
                    Rotation = table.Column<int>(type: "integer", nullable: false),
                    ScheduledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ScriptId = table.Column<Guid>(type: "uuid", nullable: true),
                    Seconds = table.Column<double>(type: "double precision", nullable: false),
                    ShareToken = table.Column<string>(type: "text", nullable: false),
                    SourceBytes = table.Column<long>(type: "bigint", nullable: false),
                    SourceKey = table.Column<string>(type: "text", nullable: true),
                    SourceName = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    TranscriptJson = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    VersionsJson = table.Column<string>(type: "text", nullable: true),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    WorkStartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_brand_videos", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_brand_videos_Status", schema: "marketing", table: "brand_videos", column: "Status");
            migrationBuilder.CreateIndex(name: "IX_brand_videos_CreatedAt", schema: "marketing", table: "brand_videos", column: "CreatedAt");
            migrationBuilder.CreateIndex(name: "IX_brand_videos_ShareToken", schema: "marketing", table: "brand_videos", column: "ShareToken");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "brand_videos", schema: "marketing");
        }
    }
}
