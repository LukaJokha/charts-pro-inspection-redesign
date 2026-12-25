using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inspection.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class VisitNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_visits_flat_id_visit_date",
                table: "visits");

            migrationBuilder.AddColumn<int>(
                name: "number",
                table: "visits",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "ix_visits_flat_id_visit_date_number",
                table: "visits",
                columns: new[] { "flat_id", "visit_date", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_visits_flat_id_visit_date_number",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "number",
                table: "visits");

            migrationBuilder.CreateIndex(
                name: "ix_visits_flat_id_visit_date",
                table: "visits",
                columns: new[] { "flat_id", "visit_date" },
                unique: true);
        }
    }
}
