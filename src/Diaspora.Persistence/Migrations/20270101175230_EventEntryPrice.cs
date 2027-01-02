using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Diaspora.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EventEntryPrice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "entry_currency",
                schema: "community_life",
                table: "community_life_events",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "entry_price",
                schema: "community_life",
                table: "community_life_events",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "entry_currency",
                schema: "community_life",
                table: "community_life_event_series",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "entry_price",
                schema: "community_life",
                table: "community_life_event_series",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "entry_currency",
                schema: "community_life",
                table: "community_life_events");

            migrationBuilder.DropColumn(
                name: "entry_price",
                schema: "community_life",
                table: "community_life_events");

            migrationBuilder.DropColumn(
                name: "entry_currency",
                schema: "community_life",
                table: "community_life_event_series");

            migrationBuilder.DropColumn(
                name: "entry_price",
                schema: "community_life",
                table: "community_life_event_series");
        }
    }
}
