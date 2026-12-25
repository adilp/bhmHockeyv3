using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BHMHockey.Api.Migrations
{
    /// <summary>
    /// League subs: one NEW table, LeagueSubRequests, with its indexes (one pending
    /// request per player per game) and foreign keys to Events, LeagueTeams and
    /// Users. Nothing existing is altered. lock_timeout 5 s as AddLeagues: the brief
    /// locks the foreign keys take are given up rather than queued, the migration
    /// rolls back whole and the running API keeps serving.
    /// SQL: docs/leagues/AddLeagueSubRequests.{up,down}.sql.
    /// </summary>
    public partial class AddLeagueSubRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.CreateTable(
                name: "LeagueSubRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    TeamId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueSubRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeagueSubRequests_Events_EventId",
                        column: x => x.EventId,
                        principalTable: "Events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LeagueSubRequests_LeagueTeams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "LeagueTeams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueSubRequests_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSubRequests_EventId_Status",
                table: "LeagueSubRequests",
                columns: new[] { "EventId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSubRequests_OnePendingPerPlayer",
                table: "LeagueSubRequests",
                columns: new[] { "EventId", "UserId" },
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSubRequests_TeamId",
                table: "LeagueSubRequests",
                column: "TeamId");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSubRequests_UserId",
                table: "LeagueSubRequests",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LeagueSubRequests");
        }
    }
}
