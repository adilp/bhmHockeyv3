START TRANSACTION;


DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261226024738_AddGameReminders') THEN
    DROP TABLE "UserGameReminders";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261226024738_AddGameReminders') THEN
    DELETE FROM "__EFMigrationsHistory"
    WHERE "MigrationId" = '20261226024738_AddGameReminders';
    END IF;
END $EF$;
COMMIT;

