using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inspection.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ElementChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "missing_count",
                table: "visits",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "second_review_state",
                table: "visits",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "NotNeeded");

            migrationBuilder.AddColumn<string>(
                name: "checks_due_json",
                table: "projects",
                type: "text",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<bool>(
                name: "outside",
                table: "photos",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "dropped_reason",
                table: "findings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "question",
                table: "findings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rule_code",
                table: "findings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "second_reviewed_at",
                table: "findings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "urgency",
                table: "findings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "cost_usd",
                table: "ai_jobs",
                type: "numeric(10,5)",
                precision: 10,
                scale: 5,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "element_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    system = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    unit = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    planned = table.Column<double>(type: "double precision", nullable: false),
                    seen = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    decision = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    decided_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    few_photos = table.Column<bool>(type: "boolean", nullable: false),
                    photo_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_element_checks", x => x.id);
                    table.ForeignKey(
                        name: "fk_element_checks_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_element_checks_visits_visit_id",
                        column: x => x.visit_id,
                        principalTable: "visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "seen_elements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    photo_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ai_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    system = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    count = table.Column<int>(type: "integer", nullable: false),
                    installed = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    what = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    certain = table.Column<bool>(type: "boolean", nullable: false),
                    cx = table.Column<double>(type: "double precision", nullable: false),
                    cy = table.Column<double>(type: "double precision", nullable: false),
                    rx = table.Column<double>(type: "double precision", nullable: false),
                    ry = table.Column<double>(type: "double precision", nullable: false),
                    same_as_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_seen_elements", x => x.id);
                    table.ForeignKey(
                        name: "fk_seen_elements_photos_photo_id",
                        column: x => x.photo_id,
                        principalTable: "photos",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_seen_elements_visits_visit_id",
                        column: x => x.visit_id,
                        principalTable: "visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_element_checks_room_id",
                table: "element_checks",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_element_checks_visit_id",
                table: "element_checks",
                column: "visit_id");

            migrationBuilder.CreateIndex(
                name: "ix_seen_elements_photo_id",
                table: "seen_elements",
                column: "photo_id");

            migrationBuilder.CreateIndex(
                name: "ix_seen_elements_visit_id",
                table: "seen_elements",
                column: "visit_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "element_checks");

            migrationBuilder.DropTable(
                name: "seen_elements");

            migrationBuilder.DropColumn(
                name: "missing_count",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "second_review_state",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "checks_due_json",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "outside",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "dropped_reason",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "question",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "rule_code",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "second_reviewed_at",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "urgency",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "cost_usd",
                table: "ai_jobs");
        }
    }
}
