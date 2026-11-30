using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>What opened each Instagram or Messenger chat (an ad, an ig.me / m.me link with ?ref=, a post), as Meta tells us.</summary>
    public partial class AddSocialReferrals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "RefSource", schema: "marketing", table: "social_conversations", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "RefCode", schema: "marketing", table: "social_conversations", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "RefAdId", schema: "marketing", table: "social_conversations", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "RefPostId", schema: "marketing", table: "social_conversations", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "RefTitle", schema: "marketing", table: "social_conversations", type: "text", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "RefAt", schema: "marketing", table: "social_conversations", type: "timestamp with time zone", nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "RefSource", schema: "marketing", table: "social_conversations");
            migrationBuilder.DropColumn(name: "RefCode", schema: "marketing", table: "social_conversations");
            migrationBuilder.DropColumn(name: "RefAdId", schema: "marketing", table: "social_conversations");
            migrationBuilder.DropColumn(name: "RefPostId", schema: "marketing", table: "social_conversations");
            migrationBuilder.DropColumn(name: "RefTitle", schema: "marketing", table: "social_conversations");
            migrationBuilder.DropColumn(name: "RefAt", schema: "marketing", table: "social_conversations");
        }
    }
}
