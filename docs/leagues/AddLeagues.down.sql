START TRANSACTION;


DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    DROP TABLE "LeagueTeamMembers";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    DROP TABLE "LeagueTeams";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    DROP TABLE "LeagueSeasons";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" DROP COLUMN "EnableRosterPositions";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" DROP COLUMN "RollOverCaptains";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" DROP COLUMN "RollOverRosters";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" DROP COLUMN "RollOverTeams";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" DROP COLUMN "SeasonLengthGames";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" DROP COLUMN "Type";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    DELETE FROM "__EFMigrationsHistory"
    WHERE "MigrationId" = '20261225024804_AddLeagues';
    END IF;
END $EF$;
COMMIT;

