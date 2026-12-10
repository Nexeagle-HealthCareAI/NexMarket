using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Social → Publish: a post written once (social_hub_posts) and each platform it goes to, with its result (social_hub_targets).</summary>
    public partial class AddSocialHub : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "social_hub_posts",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Topic = table.Column<string>(type: "text", nullable: true),
                    TopicId = table.Column<Guid>(type: "uuid", nullable: true),
                    LinkTo = table.Column<string>(type: "text", nullable: false),
                    PagePath = table.Column<string>(type: "text", nullable: true),
                    MediaKey = table.Column<string>(type: "text", nullable: true),
                    MediaType = table.Column<string>(type: "text", nullable: true),
                    MediaName = table.Column<string>(type: "text", nullable: true),
                    MediaToken = table.Column<string>(type: "text", nullable: true),
                    MediaUrl = table.Column<string>(type: "text", nullable: true),
                    ScheduledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_hub_posts", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_social_hub_posts_Status_ScheduledAt", schema: "marketing", table: "social_hub_posts", columns: new[] { "Status", "ScheduledAt" });
            migrationBuilder.CreateIndex(name: "IX_social_hub_posts_MediaToken", schema: "marketing", table: "social_hub_posts", column: "MediaToken", unique: true);
            migrationBuilder.CreateIndex(name: "IX_social_hub_posts_CreatedAt", schema: "marketing", table: "social_hub_posts", column: "CreatedAt");
            migrationBuilder.CreateTable(
                name: "social_hub_targets",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<string>(type: "text", nullable: false),
                    Mode = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: true),
                    Title = table.Column<string>(type: "text", nullable: true),
                    Place = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ExternalId = table.Column<string>(type: "text", nullable: true),
                    Url = table.Column<string>(type: "text", nullable: true),
                    Error = table.Column<string>(type: "text", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PostedBy = table.Column<string>(type: "text", nullable: true),
                    LinkId = table.Column<Guid>(type: "uuid", nullable: true),
                    SocialPostId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_social_hub_targets", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_social_hub_targets_PostId", schema: "marketing", table: "social_hub_targets", column: "PostId");
            migrationBuilder.CreateIndex(name: "IX_social_hub_targets_Status", schema: "marketing", table: "social_hub_targets", column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "social_hub_targets", schema: "marketing");
            migrationBuilder.DropTable(name: "social_hub_posts", schema: "marketing");
        }
    }
}
