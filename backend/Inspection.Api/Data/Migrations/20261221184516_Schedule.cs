using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inspection.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Schedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "late_count",
                table: "visits",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "schedule_revision_id",
                table: "visits",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "findings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Ai");

            migrationBuilder.AddColumn<bool>(
                name: "no_circle",
                table: "findings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "work_package_id",
                table: "findings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "schedule_revisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    published_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_schedule_revisions", x => x.id);
                    table.ForeignKey(
                        name: "fk_schedule_revisions_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_packages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    trade = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    start_on = table.Column<DateOnly>(type: "date", nullable: false),
                    start_precision = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    finish_on = table.Column<DateOnly>(type: "date", nullable: false),
                    finish_precision = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_packages", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_packages_schedule_revisions_revision_id",
                        column: x => x.revision_id,
                        principalTable: "schedule_revisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "package_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    flat_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expected = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    seen = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    result = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    days_late = table.Column<int>(type: "integer", nullable: true),
                    finding_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    markers_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_checks", x => x.id);
                    table.ForeignKey(
                        name: "fk_package_checks_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_package_checks_visits_visit_id",
                        column: x => x.visit_id,
                        principalTable: "visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_package_checks_work_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "work_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_package_deliverables",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    element_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    layer_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_package_deliverables", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_package_deliverables_work_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "work_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_package_dependencies",
                columns: table => new
                {
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    depends_on_package_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_package_dependencies", x => new { x.package_id, x.depends_on_package_id });
                    table.ForeignKey(
                        name: "fk_work_package_dependencies_work_packages_depends_on_package_",
                        column: x => x.depends_on_package_id,
                        principalTable: "work_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_work_package_dependencies_work_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "work_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_package_scopes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    floor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    flat_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_package_scopes", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_package_scopes_work_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "work_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_visits_schedule_revision_id",
                table: "visits",
                column: "schedule_revision_id");

            migrationBuilder.CreateIndex(
                name: "ix_findings_work_package_id",
                table: "findings",
                column: "work_package_id");

            migrationBuilder.CreateIndex(
                name: "ix_package_checks_package_id",
                table: "package_checks",
                column: "package_id");

            migrationBuilder.CreateIndex(
                name: "ix_package_checks_project_id_result",
                table: "package_checks",
                columns: new[] { "project_id", "result" });

            migrationBuilder.CreateIndex(
                name: "ix_package_checks_room_id",
                table: "package_checks",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_package_checks_visit_id",
                table: "package_checks",
                column: "visit_id");

            migrationBuilder.CreateIndex(
                name: "ix_schedule_revisions_project_id_number",
                table: "schedule_revisions",
                columns: new[] { "project_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_package_deliverables_package_id",
                table: "work_package_deliverables",
                column: "package_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_package_dependencies_depends_on_package_id",
                table: "work_package_dependencies",
                column: "depends_on_package_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_package_scopes_package_id",
                table: "work_package_scopes",
                column: "package_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_packages_revision_id_key",
                table: "work_packages",
                columns: new[] { "revision_id", "key" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_findings_work_packages_work_package_id",
                table: "findings",
                column: "work_package_id",
                principalTable: "work_packages",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_visits_schedule_revisions_schedule_revision_id",
                table: "visits",
                column: "schedule_revision_id",
                principalTable: "schedule_revisions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_findings_work_packages_work_package_id",
                table: "findings");

            migrationBuilder.DropForeignKey(
                name: "fk_visits_schedule_revisions_schedule_revision_id",
                table: "visits");

            migrationBuilder.DropTable(
                name: "package_checks");

            migrationBuilder.DropTable(
                name: "work_package_deliverables");

            migrationBuilder.DropTable(
                name: "work_package_dependencies");

            migrationBuilder.DropTable(
                name: "work_package_scopes");

            migrationBuilder.DropTable(
                name: "work_packages");

            migrationBuilder.DropTable(
                name: "schedule_revisions");

            migrationBuilder.DropIndex(
                name: "ix_visits_schedule_revision_id",
                table: "visits");

            migrationBuilder.DropIndex(
                name: "ix_findings_work_package_id",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "late_count",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "schedule_revision_id",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "no_circle",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "work_package_id",
                table: "findings");
        }
    }
}
