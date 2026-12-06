using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Migrations
{
    /// <inheritdoc />
    public partial class RecurringReviewed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Reviewed",
                table: "RecurringItems",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // Items already confirmed or dismissed were your call; only untouched suggestions get guessed.
            migrationBuilder.Sql("UPDATE RecurringItems SET Reviewed = 1 WHERE Status <> 0 OR UserEdited = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Reviewed",
                table: "RecurringItems");
        }
    }
}
