using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Diaspora.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PublisherBadges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PublisherId",
                schema: "recommendations",
                table: "recommendation_candidates",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "recommendation_publisher_badges",
                schema: "recommendations",
                columns: table => new
                {
                    PublisherId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsVerified = table.Column<bool>(type: "boolean", nullable: false),
                    SaidAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recommendation_publisher_badges", x => x.PublisherId);
                });

            migrationBuilder.CreateIndex(
                name: "ix_recommendation_candidates_publisher",
                schema: "recommendations",
                table: "recommendation_candidates",
                columns: new[] { "PublisherId", "IsVerified" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "recommendation_publisher_badges",
                schema: "recommendations");

            migrationBuilder.DropIndex(
                name: "ix_recommendation_candidates_publisher",
                schema: "recommendations",
                table: "recommendation_candidates");

            migrationBuilder.DropColumn(
                name: "PublisherId",
                schema: "recommendations",
                table: "recommendation_candidates");
        }
    }
}
