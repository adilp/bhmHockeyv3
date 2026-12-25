START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    SET LOCAL lock_timeout = '5s';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" ADD "LeagueSeasonId" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" ADD "LeagueTeam1Id" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" ADD "LeagueTeam2Id" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    CREATE INDEX "IX_Events_LeagueSeasonId" ON "Events" ("LeagueSeasonId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    CREATE INDEX "IX_Events_LeagueTeam1Id" ON "Events" ("LeagueTeam1Id");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    CREATE INDEX "IX_Events_LeagueTeam2Id" ON "Events" ("LeagueTeam2Id");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" ADD CONSTRAINT "FK_Events_LeagueSeasons_LeagueSeasonId" FOREIGN KEY ("LeagueSeasonId") REFERENCES "LeagueSeasons" ("Id") ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" ADD CONSTRAINT "FK_Events_LeagueTeams_LeagueTeam1Id" FOREIGN KEY ("LeagueTeam1Id") REFERENCES "LeagueTeams" ("Id") ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" ADD CONSTRAINT "FK_Events_LeagueTeams_LeagueTeam2Id" FOREIGN KEY ("LeagueTeam2Id") REFERENCES "LeagueTeams" ("Id") ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261225025756_AddLeagueGames', '8.0.0');
    END IF;
END $EF$;
COMMIT;

