using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BHMHockey.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddDevicePushTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DevicePushTokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Token = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    SessionId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DevicePushTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DevicePushTokens_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DevicePushTokens_Token",
                table: "DevicePushTokens",
                column: "Token",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DevicePushTokens_UserId",
                table: "DevicePushTokens",
                column: "UserId");

            // Carry over the one token each account has today, so nobody stops
            // being notified between this release and the next time they open
            // the app. Where two accounts hold the same token (two people signed
            // in on one phone before tokens moved with the login), the phone
            // goes to whoever saved it last. SessionId stays null until the
            // device next opens the app and saves its token again.
            migrationBuilder.Sql(@"
                INSERT INTO ""DevicePushTokens"" (""Id"", ""UserId"", ""Token"", ""SessionId"", ""CreatedAt"", ""UpdatedAt"")
                SELECT md5(random()::text || clock_timestamp()::text || u.""Id""::text)::uuid,
                       u.""Id"", u.""PushToken"", NULL, now(), now()
                FROM (
                    SELECT DISTINCT ON (""PushToken"") ""Id"", ""PushToken""
                    FROM ""Users""
                    WHERE ""PushToken"" IS NOT NULL AND ""PushToken"" <> ''
                      AND length(""PushToken"") <= 255 AND ""IsActive""
                    ORDER BY ""PushToken"", ""UpdatedAt"" DESC
                ) u;");

            // Users.PushToken now means ""one of this account's devices"": clear it
            // on accounts that ended up with none (the other holder of a shared
            // token, and deleted accounts).
            migrationBuilder.Sql(@"
                UPDATE ""Users"" u SET ""PushToken"" = NULL
                WHERE u.""PushToken"" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM ""DevicePushTokens"" d WHERE d.""UserId"" = u.""Id"");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DevicePushTokens");
        }
    }
}
