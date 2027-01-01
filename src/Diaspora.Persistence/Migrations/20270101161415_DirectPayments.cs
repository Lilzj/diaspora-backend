using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Diaspora.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DirectPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PayeeAccountId",
                schema: "financial",
                table: "financial_payment_intents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PayeeOwnerId",
                schema: "financial",
                table: "financial_payment_intents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayeeOwnerType",
                schema: "financial",
                table: "financial_payment_intents",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_financial_payment_intents_payee",
                schema: "financial",
                table: "financial_payment_intents",
                columns: new[] { "PayeeOwnerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "ix_financial_payment_intents_subject",
                schema: "financial",
                table: "financial_payment_intents",
                columns: new[] { "SubjectType", "SubjectId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_financial_payment_intents_payee",
                schema: "financial",
                table: "financial_payment_intents");

            migrationBuilder.DropIndex(
                name: "ix_financial_payment_intents_subject",
                schema: "financial",
                table: "financial_payment_intents");

            migrationBuilder.DropColumn(
                name: "PayeeAccountId",
                schema: "financial",
                table: "financial_payment_intents");

            migrationBuilder.DropColumn(
                name: "PayeeOwnerId",
                schema: "financial",
                table: "financial_payment_intents");

            migrationBuilder.DropColumn(
                name: "PayeeOwnerType",
                schema: "financial",
                table: "financial_payment_intents");
        }
    }
}
