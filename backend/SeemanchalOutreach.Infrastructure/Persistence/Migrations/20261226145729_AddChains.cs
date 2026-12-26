using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeemanchalOutreach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddChains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ChainId",
                schema: "marketing",
                table: "organisations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Town",
                schema: "marketing",
                table: "organisations",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "chain_members",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChainId = table.Column<Guid>(type: "uuid", nullable: false),
                    PersonId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrgKey = table.Column<string>(type: "text", nullable: false),
                    AgentId = table.Column<string>(type: "text", nullable: false),
                    ChainAdmin = table.Column<bool>(type: "boolean", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chain_members", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "chain_transfers",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChainId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromOrg = table.Column<string>(type: "text", nullable: false),
                    FromLeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToOrg = table.Column<string>(type: "text", nullable: false),
                    ToLeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    By = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chain_transfers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "chains",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    HeadOfficeKey = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chains", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_chain_members_ChainId_PersonId",
                schema: "marketing",
                table: "chain_members",
                columns: new[] { "ChainId", "PersonId" });

            migrationBuilder.CreateIndex(
                name: "IX_chain_members_OrgKey_AgentId",
                schema: "marketing",
                table: "chain_members",
                columns: new[] { "OrgKey", "AgentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_chain_transfers_ChainId_At",
                schema: "marketing",
                table: "chain_transfers",
                columns: new[] { "ChainId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_chain_transfers_FromOrg_FromLeadId",
                schema: "marketing",
                table: "chain_transfers",
                columns: new[] { "FromOrg", "FromLeadId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chain_members",
                schema: "marketing");

            migrationBuilder.DropTable(
                name: "chain_transfers",
                schema: "marketing");

            migrationBuilder.DropTable(
                name: "chains",
                schema: "marketing");

            migrationBuilder.DropColumn(
                name: "ChainId",
                schema: "marketing",
                table: "organisations");

            migrationBuilder.DropColumn(
                name: "Town",
                schema: "marketing",
                table: "organisations");
        }
    }
}
