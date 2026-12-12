using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Social → Ads: ads made in NexMarket (meta_ads), automatic rules (meta_ad_rules) and what was changed on each campaign (meta_ad_changes).</summary>
    public partial class AddMetaAds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "meta_ads",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Goal = table.Column<string>(type: "text", nullable: false),
                    PlacesJson = table.Column<string>(type: "text", nullable: false),
                    AgeMin = table.Column<int>(type: "integer", nullable: false),
                    AgeMax = table.Column<int>(type: "integer", nullable: false),
                    Languages = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    Headline = table.Column<string>(type: "text", nullable: true),
                    FormId = table.Column<string>(type: "text", nullable: true),
                    FormName = table.Column<string>(type: "text", nullable: true),
                    PagePath = table.Column<string>(type: "text", nullable: true),
                    Phone = table.Column<string>(type: "text", nullable: true),
                    MediaKey = table.Column<string>(type: "text", nullable: true),
                    MediaType = table.Column<string>(type: "text", nullable: true),
                    MediaName = table.Column<string>(type: "text", nullable: true),
                    MediaToken = table.Column<string>(type: "text", nullable: true),
                    MediaUrl = table.Column<string>(type: "text", nullable: true),
                    DailyBudget = table.Column<int>(type: "integer", nullable: false),
                    StartOn = table.Column<DateOnly>(type: "date", nullable: true),
                    EndOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    CampaignId = table.Column<string>(type: "text", nullable: true),
                    AdSetId = table.Column<string>(type: "text", nullable: true),
                    AdId = table.Column<string>(type: "text", nullable: true),
                    CreativeId = table.Column<string>(type: "text", nullable: true),
                    LinkId = table.Column<Guid>(type: "uuid", nullable: true),
                    HubPostId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PublishedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_meta_ads", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_meta_ads_Status", schema: "marketing", table: "meta_ads", column: "Status");
            migrationBuilder.CreateIndex(name: "IX_meta_ads_CampaignId", schema: "marketing", table: "meta_ads", column: "CampaignId");
            migrationBuilder.CreateIndex(name: "IX_meta_ads_MediaToken", schema: "marketing", table: "meta_ads", column: "MediaToken", unique: true);
            migrationBuilder.CreateTable(
                name: "meta_ad_rules",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    IsOn = table.Column<bool>(type: "boolean", nullable: false),
                    CampaignId = table.Column<string>(type: "text", nullable: true),
                    CampaignName = table.Column<string>(type: "text", nullable: true),
                    MinSpend = table.Column<int>(type: "integer", nullable: false),
                    CostPerPatient = table.Column<int>(type: "integer", nullable: false),
                    WindowDays = table.Column<int>(type: "integer", nullable: false),
                    RaisePercent = table.Column<int>(type: "integer", nullable: false),
                    RaiseCap = table.Column<int>(type: "integer", nullable: false),
                    LastRunAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastAction = table.Column<string>(type: "text", nullable: true),
                    LastActionAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_meta_ad_rules", x => x.Id);
                });
            migrationBuilder.CreateTable(
                name: "meta_ad_changes",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<string>(type: "text", nullable: false),
                    CampaignName = table.Column<string>(type: "text", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    By = table.Column<string>(type: "text", nullable: false),
                    RuleId = table.Column<Guid>(type: "uuid", nullable: true),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_meta_ad_changes", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_meta_ad_changes_CampaignId_At", schema: "marketing", table: "meta_ad_changes", columns: new[] { "CampaignId", "At" });
            migrationBuilder.CreateIndex(name: "IX_meta_ad_changes_At", schema: "marketing", table: "meta_ad_changes", column: "At");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "meta_ad_changes", schema: "marketing");
            migrationBuilder.DropTable(name: "meta_ad_rules", schema: "marketing");
            migrationBuilder.DropTable(name: "meta_ads", schema: "marketing");
        }
    }
}
