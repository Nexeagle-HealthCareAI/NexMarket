using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <summary>Leads: the day the person said they'll come, and the evening-before and same-morning WhatsApp reminders sent for it.</summary>
    public partial class AddLeadVisits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(name: "VisitOn", schema: "marketing", table: "leads", type: "date", nullable: true);
            migrationBuilder.AddColumn<string>(name: "VisitTime", schema: "marketing", table: "leads", type: "text", nullable: true);
            migrationBuilder.AddColumn<string>(name: "VisitDoctor", schema: "marketing", table: "leads", type: "text", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "VisitSetAt", schema: "marketing", table: "leads", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "RemindedEveAt", schema: "marketing", table: "leads", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "RemindedMorningAt", schema: "marketing", table: "leads", type: "timestamp with time zone", nullable: true);
            migrationBuilder.CreateIndex(name: "IX_leads_VisitOn", schema: "marketing", table: "leads", column: "VisitOn");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_leads_VisitOn", schema: "marketing", table: "leads");
            migrationBuilder.DropColumn(name: "VisitOn", schema: "marketing", table: "leads");
            migrationBuilder.DropColumn(name: "VisitTime", schema: "marketing", table: "leads");
            migrationBuilder.DropColumn(name: "VisitDoctor", schema: "marketing", table: "leads");
            migrationBuilder.DropColumn(name: "VisitSetAt", schema: "marketing", table: "leads");
            migrationBuilder.DropColumn(name: "RemindedEveAt", schema: "marketing", table: "leads");
            migrationBuilder.DropColumn(name: "RemindedMorningAt", schema: "marketing", table: "leads");
        }
    }
}
