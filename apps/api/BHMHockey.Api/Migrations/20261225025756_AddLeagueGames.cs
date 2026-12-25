using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BHMHockey.Api.Migrations
{
    /// <summary>
    /// League games: three NEW nullable columns on Events (LeagueSeasonId,
    /// LeagueTeam1Id, LeagueTeam2Id), their indexes and foreign keys. Nothing
    /// existing is altered or dropped. Every existing game has NULL in all three
    /// and stays a pickup game; nullable columns without a default rewrite no row.
    /// The indexes are built over a table whose new columns are all NULL, and the
    /// foreign keys have nothing to check.
    ///
    /// Runs at startup in one transaction with lock_timeout 5 s (as AddLeagues): the
    /// brief locks on Events, LeagueSeasons and LeagueTeams are given up rather than
    /// queued behind a long transaction, the migration rolls back whole, and the
    /// running API keeps serving. The previous build never names these columns.
    ///
    /// SQL for both directions: docs/leagues/AddLeagueGames.{up,down}.sql.
    /// </summary>
    public partial class AddLeagueGames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AddColumn<Guid>(
                name: "LeagueSeasonId",
                table: "Events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LeagueTeam1Id",
                table: "Events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LeagueTeam2Id",
                table: "Events",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Events_LeagueSeasonId",
                table: "Events",
                column: "LeagueSeasonId");

            migrationBuilder.CreateIndex(
                name: "IX_Events_LeagueTeam1Id",
                table: "Events",
                column: "LeagueTeam1Id");

            migrationBuilder.CreateIndex(
                name: "IX_Events_LeagueTeam2Id",
                table: "Events",
                column: "LeagueTeam2Id");

            migrationBuilder.AddForeignKey(
                name: "FK_Events_LeagueSeasons_LeagueSeasonId",
                table: "Events",
                column: "LeagueSeasonId",
                principalTable: "LeagueSeasons",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Events_LeagueTeams_LeagueTeam1Id",
                table: "Events",
                column: "LeagueTeam1Id",
                principalTable: "LeagueTeams",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Events_LeagueTeams_LeagueTeam2Id",
                table: "Events",
                column: "LeagueTeam2Id",
                principalTable: "LeagueTeams",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Events_LeagueSeasons_LeagueSeasonId",
                table: "Events");

            migrationBuilder.DropForeignKey(
                name: "FK_Events_LeagueTeams_LeagueTeam1Id",
                table: "Events");

            migrationBuilder.DropForeignKey(
                name: "FK_Events_LeagueTeams_LeagueTeam2Id",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_Events_LeagueSeasonId",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_Events_LeagueTeam1Id",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_Events_LeagueTeam2Id",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "LeagueSeasonId",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "LeagueTeam1Id",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "LeagueTeam2Id",
                table: "Events");
        }
    }
}
