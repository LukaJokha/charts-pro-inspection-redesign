using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inspection.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Defects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "defects_applied_at",
                table: "visits",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "defect_id",
                table: "findings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "defects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    flat_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    opened_visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    opened_on = table.Column<DateOnly>(type: "date", nullable: false),
                    latest_finding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_seen_on = table.Column<DateOnly>(type: "date", nullable: false),
                    closed_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_in_visit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_defects", x => x.id);
                    table.ForeignKey(
                        name: "fk_defects_flats_flat_id",
                        column: x => x.flat_id,
                        principalTable: "flats",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_defects_visits_opened_visit_id",
                        column: x => x.opened_visit_id,
                        principalTable: "visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_findings_defect_id",
                table: "findings",
                column: "defect_id");

            migrationBuilder.CreateIndex(
                name: "ix_defects_flat_id_status",
                table: "defects",
                columns: new[] { "flat_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_defects_opened_visit_id",
                table: "defects",
                column: "opened_visit_id");

            migrationBuilder.CreateIndex(
                name: "ix_defects_project_id",
                table: "defects",
                column: "project_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "defects");

            migrationBuilder.DropIndex(
                name: "ix_findings_defect_id",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "defects_applied_at",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "defect_id",
                table: "findings");
        }
    }
}
