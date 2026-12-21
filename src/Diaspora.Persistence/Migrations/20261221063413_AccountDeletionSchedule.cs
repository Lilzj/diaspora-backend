using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Diaspora.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountDeletionSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletionScheduledFor",
                schema: "identity",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_users_deletion_scheduled_for",
                schema: "identity",
                table: "users",
                column: "DeletionScheduledFor",
                filter: "\"DeletionScheduledFor\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_users_deletion_scheduled_for",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "DeletionScheduledFor",
                schema: "identity",
                table: "users");
        }
    }
}
