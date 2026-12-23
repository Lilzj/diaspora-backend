using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Diaspora.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CommunityOwnershipOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_community_ownership_transfers_open",
                schema: "community_programme",
                table: "community_ownership_transfers",
                column: "CommunityId",
                unique: true,
                filter: "\"Status\" = 'Offered'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_community_ownership_transfers_open",
                schema: "community_programme",
                table: "community_ownership_transfers");
        }
    }
}
