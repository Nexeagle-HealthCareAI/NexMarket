using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHmsLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "hms_admission_requests",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    Phone = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: true),
                    DoctorId = table.Column<string>(type: "text", nullable: false),
                    DoctorName = table.Column<string>(type: "text", nullable: true),
                    PlannedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    ReferralId = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    DeclineReason = table.Column<string>(type: "text", nullable: true),
                    RequestedBy = table.Column<string>(type: "text", nullable: false),
                    RequestedByName = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hms_admission_requests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "hms_admissions",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordId = table.Column<string>(type: "text", nullable: false),
                    AdmissionNo = table.Column<string>(type: "text", nullable: true),
                    PatientId = table.Column<string>(type: "text", nullable: true),
                    AdmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DischargedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DaysStayed = table.Column<int>(type: "integer", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: true),
                    DoctorId = table.Column<string>(type: "text", nullable: true),
                    DoctorName = table.Column<string>(type: "text", nullable: true),
                    Phone = table.Column<string>(type: "text", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: true),
                    Age = table.Column<int>(type: "integer", nullable: true),
                    Sex = table.Column<string>(type: "text", nullable: true),
                    Block = table.Column<string>(type: "text", nullable: true),
                    District = table.Column<string>(type: "text", nullable: true),
                    City = table.Column<string>(type: "text", nullable: true),
                    Pincode = table.Column<string>(type: "text", nullable: true),
                    Diagnosis = table.Column<string>(type: "text", nullable: true),
                    Procedure = table.Column<string>(type: "text", nullable: true),
                    Bill = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    PayerType = table.Column<string>(type: "text", nullable: true),
                    PayerName = table.Column<string>(type: "text", nullable: true),
                    ReferralSource = table.Column<string>(type: "text", nullable: true),
                    ReferralName = table.Column<string>(type: "text", nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtHms = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hms_admissions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "hms_visits",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordId = table.Column<string>(type: "text", nullable: false),
                    PatientId = table.Column<string>(type: "text", nullable: true),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: true),
                    DoctorId = table.Column<string>(type: "text", nullable: true),
                    DoctorName = table.Column<string>(type: "text", nullable: true),
                    Phone = table.Column<string>(type: "text", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: true),
                    Age = table.Column<int>(type: "integer", nullable: true),
                    Sex = table.Column<string>(type: "text", nullable: true),
                    Block = table.Column<string>(type: "text", nullable: true),
                    District = table.Column<string>(type: "text", nullable: true),
                    City = table.Column<string>(type: "text", nullable: true),
                    Pincode = table.Column<string>(type: "text", nullable: true),
                    Problem = table.Column<string>(type: "text", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    BookingSource = table.Column<string>(type: "text", nullable: true),
                    Campaign = table.Column<string>(type: "text", nullable: true),
                    Referrer = table.Column<string>(type: "text", nullable: true),
                    ReferrerType = table.Column<string>(type: "text", nullable: true),
                    MarketingConsent = table.Column<bool>(type: "boolean", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtHms = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hms_visits", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_hms_admission_requests_LeadId",
                schema: "marketing",
                table: "hms_admission_requests",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_hms_admission_requests_Phone",
                schema: "marketing",
                table: "hms_admission_requests",
                column: "Phone");

            migrationBuilder.CreateIndex(
                name: "IX_hms_admission_requests_ReferralId",
                schema: "marketing",
                table: "hms_admission_requests",
                column: "ReferralId");

            migrationBuilder.CreateIndex(
                name: "IX_hms_admissions_AdmittedAt",
                schema: "marketing",
                table: "hms_admissions",
                column: "AdmittedAt");

            migrationBuilder.CreateIndex(
                name: "IX_hms_admissions_LeadId",
                schema: "marketing",
                table: "hms_admissions",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_hms_admissions_Phone",
                schema: "marketing",
                table: "hms_admissions",
                column: "Phone");

            migrationBuilder.CreateIndex(
                name: "IX_hms_admissions_RecordId",
                schema: "marketing",
                table: "hms_admissions",
                column: "RecordId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_hms_visits_Day",
                schema: "marketing",
                table: "hms_visits",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_hms_visits_LeadId",
                schema: "marketing",
                table: "hms_visits",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_hms_visits_Phone",
                schema: "marketing",
                table: "hms_visits",
                column: "Phone");

            migrationBuilder.CreateIndex(
                name: "IX_hms_visits_RecordId",
                schema: "marketing",
                table: "hms_visits",
                column: "RecordId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "hms_admission_requests",
                schema: "marketing");

            migrationBuilder.DropTable(
                name: "hms_admissions",
                schema: "marketing");

            migrationBuilder.DropTable(
                name: "hms_visits",
                schema: "marketing");
        }
    }
}
