using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Migrations
{
    /// <inheritdoc />
    public partial class TransferPairs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AddedFromTransfer",
                table: "Transactions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "TransferPairId",
                table: "Transactions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImportName",
                table: "Accounts",
                type: "TEXT",
                maxLength: 100,
                nullable: true,
                collation: "NOCASE");

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_TransferPairId",
                table: "Transactions",
                column: "TransferPairId");

            // Accounts made by earlier imports are still named the way the bank files name them (unless renamed since).
            migrationBuilder.Sql("UPDATE Accounts SET ImportName = Name WHERE ImportName IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Transactions_TransferPairId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "AddedFromTransfer",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "TransferPairId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ImportName",
                table: "Accounts");
        }
    }
}
