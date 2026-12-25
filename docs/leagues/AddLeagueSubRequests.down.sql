START TRANSACTION;


DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    DROP TABLE "LeagueSubRequests";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    DELETE FROM "__EFMigrationsHistory"
    WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests';
    END IF;
END $EF$;
COMMIT;

