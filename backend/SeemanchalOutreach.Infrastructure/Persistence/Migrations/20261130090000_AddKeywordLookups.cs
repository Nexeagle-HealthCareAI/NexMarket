using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Keyword Planner look-ups made from NexMarket, kept 30 days (kw_lookups), and each district's last 12 months of searches.</summary>
    public partial class AddKeywordLookups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "VolumeJson", schema: "marketing", table: "kw_area_volumes", type: "text", nullable: true);
            migrationBuilder.CreateTable(
                name: "kw_lookups",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Query = table.Column<string>(type: "text", nullable: false),
                    Result = table.Column<string>(type: "text", nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_kw_lookups", x => x.Id);
                });
            migrationBuilder.CreateIndex(name: "IX_kw_lookups_Key", schema: "marketing", table: "kw_lookups", column: "Key");
            migrationBuilder.CreateIndex(name: "IX_kw_lookups_CreatedAt", schema: "marketing", table: "kw_lookups", column: "CreatedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "kw_lookups", schema: "marketing");
            migrationBuilder.DropColumn(name: "VolumeJson", schema: "marketing", table: "kw_area_volumes");
        }
    }
}
