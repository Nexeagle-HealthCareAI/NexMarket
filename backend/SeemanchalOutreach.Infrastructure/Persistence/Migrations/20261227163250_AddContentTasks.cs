using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddContentTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "content_tasks",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Owner = table.Column<string>(type: "text", nullable: true),
                    PlatformsJson = table.Column<string>(type: "text", nullable: false),
                    MarksJson = table.Column<string>(type: "text", nullable: false),
                    Remind = table.Column<bool>(type: "boolean", nullable: false),
                    RepeatWeekly = table.Column<bool>(type: "boolean", nullable: false),
                    RepeatOf = table.Column<Guid>(type: "uuid", nullable: true),
                    DoneAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DoneBy = table.Column<string>(type: "text", nullable: true),
                    DoneVia = table.Column<string>(type: "text", nullable: true),
                    SkippedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_content_tasks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_content_tasks_DueAt",
                schema: "marketing",
                table: "content_tasks",
                column: "DueAt");

            migrationBuilder.CreateIndex(
                name: "IX_content_tasks_Owner",
                schema: "marketing",
                table: "content_tasks",
                column: "Owner");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "content_tasks",
                schema: "marketing");
        }
    }
}
