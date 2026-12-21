using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>WhatsApp chats get labels and a short note; call backs list the people the team promised to phone.</summary>
    public partial class AddCallbacksAndChatNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Labels",
                schema: "marketing",
                table: "wa_conversations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                schema: "marketing",
                table: "wa_conversations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NotesAt",
                schema: "marketing",
                table: "wa_conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NotesBy",
                schema: "marketing",
                table: "wa_conversations",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "callbacks",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Phone = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    AssignedTo = table.Column<string>(type: "text", nullable: true),
                    Outcome = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    DoneAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DoneBy = table.Column<string>(type: "text", nullable: true),
                    LateAlertAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_callbacks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_callbacks_Phone",
                schema: "marketing",
                table: "callbacks",
                column: "Phone");

            migrationBuilder.CreateIndex(
                name: "IX_callbacks_Status_DueAt",
                schema: "marketing",
                table: "callbacks",
                columns: new[] { "Status", "DueAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "callbacks",
                schema: "marketing");

            migrationBuilder.DropColumn(
                name: "Labels",
                schema: "marketing",
                table: "wa_conversations");

            migrationBuilder.DropColumn(
                name: "Notes",
                schema: "marketing",
                table: "wa_conversations");

            migrationBuilder.DropColumn(
                name: "NotesAt",
                schema: "marketing",
                table: "wa_conversations");

            migrationBuilder.DropColumn(
                name: "NotesBy",
                schema: "marketing",
                table: "wa_conversations");
        }
    }
}
