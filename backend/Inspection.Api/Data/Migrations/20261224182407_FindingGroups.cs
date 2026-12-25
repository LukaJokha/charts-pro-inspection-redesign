using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inspection.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FindingGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "circle_cut",
                table: "seen_elements",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "circle_cut",
                table: "findings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "group",
                table: "findings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Issue");

            migrationBuilder.AddColumn<string>(
                name: "uncertain_reason",
                table: "findings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "unknown_label",
                table: "findings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "finding_id",
                table: "element_checks",
                type: "uuid",
                nullable: true);

            // Findings from before the groups: the same rule, from what was stored about them.
            migrationBuilder.Sql("""
                UPDATE findings SET
                    "group" = CASE WHEN uncertain THEN 'Uncertain' WHEN kind = 'Overdue' THEN 'Deadline' ELSE 'Issue' END,
                    uncertain_reason = CASE WHEN uncertain AND question IS NOT NULL THEN 'the AI cannot tell from the photo alone'
                                            WHEN uncertain THEN 'the AI is not sure' END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "circle_cut",
                table: "seen_elements");

            migrationBuilder.DropColumn(
                name: "circle_cut",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "group",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "uncertain_reason",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "unknown_label",
                table: "findings");

            migrationBuilder.DropColumn(
                name: "finding_id",
                table: "element_checks");
        }
    }
}
