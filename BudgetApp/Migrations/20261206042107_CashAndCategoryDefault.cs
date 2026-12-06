using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Migrations
{
    /// <inheritdoc />
    public partial class CashAndCategoryDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CashForId",
                table: "Transactions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CashPairId",
                table: "Transactions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CategoryAllFromMerchant",
                table: "AppUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: true); // existing users keep today's behaviour: a category change applies to the whole merchant

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_CashForId",
                table: "Transactions",
                column: "CashForId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Transactions_CashForId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "CashForId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "CashPairId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "CategoryAllFromMerchant",
                table: "AppUsers");
        }
    }
}
