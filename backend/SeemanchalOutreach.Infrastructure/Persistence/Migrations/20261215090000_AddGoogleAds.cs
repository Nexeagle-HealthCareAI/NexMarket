using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Google Ads: campaign drafts for approval, the change log, WhatsApp click codes and lead-form leads.</summary>
    public partial class AddGoogleAds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "google_ad_changes",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<string>(type: "text", nullable: false),
                    CampaignName = table.Column<string>(type: "text", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    By = table.Column<string>(type: "text", nullable: false),
                    ByName = table.Column<string>(type: "text", nullable: true),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_google_ad_changes", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_google_ad_changes_CampaignId", schema: "marketing", table: "google_ad_changes", column: "CampaignId");
            migrationBuilder.CreateIndex(name: "IX_google_ad_changes_At", schema: "marketing", table: "google_ad_changes", column: "At");
            migrationBuilder.CreateTable(
                name: "google_ad_clicks",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "text", nullable: false),
                    Gclid = table.Column<string>(type: "text", nullable: true),
                    Gbraid = table.Column<string>(type: "text", nullable: true),
                    Wbraid = table.Column<string>(type: "text", nullable: true),
                    CampaignId = table.Column<string>(type: "text", nullable: true),
                    AdGroupId = table.Column<string>(type: "text", nullable: true),
                    Keyword = table.Column<string>(type: "text", nullable: true),
                    Page = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_google_ad_clicks", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_google_ad_clicks_Code", schema: "marketing", table: "google_ad_clicks", column: "Code", unique: true);
            migrationBuilder.CreateIndex(name: "IX_google_ad_clicks_LeadId", schema: "marketing", table: "google_ad_clicks", column: "LeadId");
            migrationBuilder.CreateIndex(name: "IX_google_ad_clicks_CampaignId", schema: "marketing", table: "google_ad_clicks", column: "CampaignId");
            migrationBuilder.CreateTable(
                name: "google_ad_drafts",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Goal = table.Column<string>(type: "text", nullable: false),
                    PlacesJson = table.Column<string>(type: "text", nullable: false),
                    Languages = table.Column<string>(type: "text", nullable: false),
                    PresenceOnly = table.Column<bool>(type: "boolean", nullable: false),
                    KeywordsJson = table.Column<string>(type: "text", nullable: false),
                    Negatives = table.Column<string>(type: "text", nullable: false),
                    HeadlinesJson = table.Column<string>(type: "text", nullable: false),
                    DescriptionsJson = table.Column<string>(type: "text", nullable: false),
                    PagePath = table.Column<string>(type: "text", nullable: true),
                    CallButton = table.Column<bool>(type: "boolean", nullable: false),
                    Phone = table.Column<string>(type: "text", nullable: true),
                    DailyBudget = table.Column<int>(type: "integer", nullable: false),
                    MaxCpc = table.Column<int>(type: "integer", nullable: true),
                    StartOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ReviewNote = table.Column<string>(type: "text", nullable: true),
                    SubmittedBy = table.Column<string>(type: "text", nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ApprovedBy = table.Column<string>(type: "text", nullable: true),
                    ApprovedByName = table.Column<string>(type: "text", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartMode = table.Column<string>(type: "text", nullable: false),
                    CampaignId = table.Column<string>(type: "text", nullable: true),
                    Error = table.Column<string>(type: "text", nullable: true),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_google_ad_drafts", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_google_ad_drafts_Status", schema: "marketing", table: "google_ad_drafts", column: "Status");
            migrationBuilder.CreateTable(
                name: "google_form_leads",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GoogleLeadId = table.Column<string>(type: "text", nullable: false),
                    FormId = table.Column<string>(type: "text", nullable: true),
                    CampaignId = table.Column<string>(type: "text", nullable: true),
                    AdGroupId = table.Column<string>(type: "text", nullable: true),
                    Gclid = table.Column<string>(type: "text", nullable: true),
                    FieldsJson = table.Column<string>(type: "text", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: true),
                    Phone = table.Column<string>(type: "text", nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsTest = table.Column<bool>(type: "boolean", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    ReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_google_form_leads", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_google_form_leads_GoogleLeadId", schema: "marketing", table: "google_form_leads", column: "GoogleLeadId", unique: true);
            migrationBuilder.CreateIndex(name: "IX_google_form_leads_CampaignId", schema: "marketing", table: "google_form_leads", column: "CampaignId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "google_form_leads", schema: "marketing");
            migrationBuilder.DropTable(name: "google_ad_drafts", schema: "marketing");
            migrationBuilder.DropTable(name: "google_ad_clicks", schema: "marketing");
            migrationBuilder.DropTable(name: "google_ad_changes", schema: "marketing");
        }
    }
}
