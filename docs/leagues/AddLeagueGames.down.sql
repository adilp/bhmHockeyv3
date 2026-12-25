START TRANSACTION;


DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" DROP CONSTRAINT "FK_Events_LeagueSeasons_LeagueSeasonId";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" DROP CONSTRAINT "FK_Events_LeagueTeams_LeagueTeam1Id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" DROP CONSTRAINT "FK_Events_LeagueTeams_LeagueTeam2Id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    DROP INDEX "IX_Events_LeagueSeasonId";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    DROP INDEX "IX_Events_LeagueTeam1Id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    DROP INDEX "IX_Events_LeagueTeam2Id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" DROP COLUMN "LeagueSeasonId";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" DROP COLUMN "LeagueTeam1Id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    ALTER TABLE "Events" DROP COLUMN "LeagueTeam2Id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225025756_AddLeagueGames') THEN
    DELETE FROM "__EFMigrationsHistory"
    WHERE "MigrationId" = '20261225025756_AddLeagueGames';
    END IF;
END $EF$;
COMMIT;

