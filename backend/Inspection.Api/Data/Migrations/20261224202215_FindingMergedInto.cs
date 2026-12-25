using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inspection.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FindingMergedInto : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "merged_into_id",
                table: "findings",
                type: "uuid",
                nullable: true);

            // Findings joined before this column: the reason names the finding they were joined with. Only where that is one finding.
            migrationBuilder.Sql("""
                UPDATE findings m SET merged_into_id = k.id FROM findings k
                WHERE k.visit_id = m.visit_id AND k.dropped_reason IS NULL AND m.dropped_reason = 'Same as "' || k.title || '".'
                    AND NOT EXISTS (SELECT 1 FROM findings o WHERE o.visit_id = k.visit_id AND o.id <> k.id AND o.dropped_reason IS NULL AND o.title = k.title);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "merged_into_id",
                table: "findings");
        }
    }
}
