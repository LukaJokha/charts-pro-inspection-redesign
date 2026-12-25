using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inspection.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Drawings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_floors_project_id_name",
                table: "floors");

            migrationBuilder.DropIndex(
                name: "ix_flats_floor_id_name",
                table: "flats");

            migrationBuilder.AddColumn<Guid>(
                name: "drawing_id",
                table: "visits",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "room_id",
                table: "photos",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "floors",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "drawing_id",
                table: "floors",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "elevation",
                table: "floors",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "height",
                table: "floors",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "plan_depth",
                table: "floors",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "plan_json",
                table: "floors",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "plan_width",
                table: "floors",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "flats",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "area_m2",
                table: "flats",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "label_x",
                table: "flats",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "label_y",
                table: "flats",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "outline_json",
                table: "flats",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "drawings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    uploaded_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    published_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    unit_to_metres = table.Column<double>(type: "double precision", nullable: true),
                    floors_json = table.Column<string>(type: "text", nullable: true),
                    draft_json = table.Column<string>(type: "text", nullable: true),
                    draft_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_drawings", x => x.id);
                    table.ForeignKey(
                        name: "fk_drawings_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "rooms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    flat_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    outline_json = table.Column<string>(type: "text", nullable: false),
                    label_x = table.Column<double>(type: "double precision", nullable: false),
                    label_y = table.Column<double>(type: "double precision", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rooms", x => x.id);
                    table.ForeignKey(
                        name: "fk_rooms_flats_flat_id",
                        column: x => x.flat_id,
                        principalTable: "flats",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "drawing_blocks",
                columns: table => new
                {
                    drawing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    block_name = table.Column<string>(type: "text", nullable: false),
                    element_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    ignored = table.Column<bool>(type: "boolean", nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false),
                    systems = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_drawing_blocks", x => new { x.drawing_id, x.block_name });
                    table.ForeignKey(
                        name: "fk_drawing_blocks_drawings_drawing_id",
                        column: x => x.drawing_id,
                        principalTable: "drawings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "drawing_files",
                columns: table => new
                {
                    drawing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bytes = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_drawing_files", x => x.drawing_id);
                    table.ForeignKey(
                        name: "fk_drawing_files_drawings_drawing_id",
                        column: x => x.drawing_id,
                        principalTable: "drawings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "drawing_layers",
                columns: table => new
                {
                    drawing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    layer_name = table.Column<string>(type: "text", nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    system = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    lines = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    info_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_drawing_layers", x => new { x.drawing_id, x.layer_name });
                    table.ForeignKey(
                        name: "fk_drawing_layers_drawings_drawing_id",
                        column: x => x.drawing_id,
                        principalTable: "drawings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "expected_elements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    drawing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    floor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    flat_id = table.Column<Guid>(type: "uuid", nullable: true),
                    room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    system = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    unit = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    quantity = table.Column<double>(type: "double precision", nullable: false),
                    geometry_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_expected_elements", x => x.id);
                    table.ForeignKey(
                        name: "fk_expected_elements_drawings_drawing_id",
                        column: x => x.drawing_id,
                        principalTable: "drawings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_expected_elements_flats_flat_id",
                        column: x => x.flat_id,
                        principalTable: "flats",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_expected_elements_floors_floor_id",
                        column: x => x.floor_id,
                        principalTable: "floors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_expected_elements_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_visits_drawing_id",
                table: "visits",
                column: "drawing_id");

            migrationBuilder.CreateIndex(
                name: "ix_photos_room_id",
                table: "photos",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_floors_project_id_name",
                table: "floors",
                columns: new[] { "project_id", "name" },
                unique: true,
                filter: "archived_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_flats_floor_id_name",
                table: "flats",
                columns: new[] { "floor_id", "name" },
                unique: true,
                filter: "archived_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_drawings_project_id_revision",
                table: "drawings",
                columns: new[] { "project_id", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_expected_elements_drawing_id_flat_id",
                table: "expected_elements",
                columns: new[] { "drawing_id", "flat_id" });

            migrationBuilder.CreateIndex(
                name: "ix_expected_elements_drawing_id_floor_id",
                table: "expected_elements",
                columns: new[] { "drawing_id", "floor_id" });

            migrationBuilder.CreateIndex(
                name: "ix_expected_elements_flat_id",
                table: "expected_elements",
                column: "flat_id");

            migrationBuilder.CreateIndex(
                name: "ix_expected_elements_floor_id",
                table: "expected_elements",
                column: "floor_id");

            migrationBuilder.CreateIndex(
                name: "ix_expected_elements_room_id",
                table: "expected_elements",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_rooms_flat_id_name",
                table: "rooms",
                columns: new[] { "flat_id", "name" },
                unique: true,
                filter: "archived_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_rooms_project_id",
                table: "rooms",
                column: "project_id");

            migrationBuilder.AddForeignKey(
                name: "fk_photos_rooms_room_id",
                table: "photos",
                column: "room_id",
                principalTable: "rooms",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_visits_drawings_drawing_id",
                table: "visits",
                column: "drawing_id",
                principalTable: "drawings",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_photos_rooms_room_id",
                table: "photos");

            migrationBuilder.DropForeignKey(
                name: "fk_visits_drawings_drawing_id",
                table: "visits");

            migrationBuilder.DropTable(
                name: "drawing_blocks");

            migrationBuilder.DropTable(
                name: "drawing_files");

            migrationBuilder.DropTable(
                name: "drawing_layers");

            migrationBuilder.DropTable(
                name: "expected_elements");

            migrationBuilder.DropTable(
                name: "drawings");

            migrationBuilder.DropTable(
                name: "rooms");

            migrationBuilder.DropIndex(
                name: "ix_visits_drawing_id",
                table: "visits");

            migrationBuilder.DropIndex(
                name: "ix_photos_room_id",
                table: "photos");

            migrationBuilder.DropIndex(
                name: "ix_floors_project_id_name",
                table: "floors");

            migrationBuilder.DropIndex(
                name: "ix_flats_floor_id_name",
                table: "flats");

            migrationBuilder.DropColumn(
                name: "drawing_id",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "room_id",
                table: "photos");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "floors");

            migrationBuilder.DropColumn(
                name: "drawing_id",
                table: "floors");

            migrationBuilder.DropColumn(
                name: "elevation",
                table: "floors");

            migrationBuilder.DropColumn(
                name: "height",
                table: "floors");

            migrationBuilder.DropColumn(
                name: "plan_depth",
                table: "floors");

            migrationBuilder.DropColumn(
                name: "plan_json",
                table: "floors");

            migrationBuilder.DropColumn(
                name: "plan_width",
                table: "floors");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "flats");

            migrationBuilder.DropColumn(
                name: "area_m2",
                table: "flats");

            migrationBuilder.DropColumn(
                name: "label_x",
                table: "flats");

            migrationBuilder.DropColumn(
                name: "label_y",
                table: "flats");

            migrationBuilder.DropColumn(
                name: "outline_json",
                table: "flats");

            migrationBuilder.CreateIndex(
                name: "ix_floors_project_id_name",
                table: "floors",
                columns: new[] { "project_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_flats_floor_id_name",
                table: "flats",
                columns: new[] { "floor_id", "name" },
                unique: true);
        }
    }
}
