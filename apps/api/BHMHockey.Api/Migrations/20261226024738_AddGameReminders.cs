using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BHMHockey.Api.Migrations
{
    /// <summary>
    /// Personal game reminders: one NEW table, UserGameReminders (one row per user who set
    /// one), with a foreign key to Users. Nothing existing is altered. lock_timeout 5 s as
    /// AddLeagues: the brief lock the foreign key takes on Users is given up rather than
    /// queued, the migration rolls back whole and the running API keeps serving.
    /// SQL: docs/game-reminders/AddGameReminders.{up,down}.sql.
    /// </summary>
    public partial class AddGameReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.CreateTable(
                name: "UserGameReminders",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    DayBefore = table.Column<bool>(type: "boolean", nullable: false),
                    Time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    LastSentOn = table.Column<DateOnly>(type: "date", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserGameReminders", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_UserGameReminders_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserGameReminders_Enabled",
                table: "UserGameReminders",
                column: "Enabled",
                filter: "\"Enabled\" = true");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserGameReminders");
        }
    }
}
