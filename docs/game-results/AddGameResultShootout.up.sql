START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    SET LOCAL lock_timeout = '5s';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" ADD "ShootoutScorerPlayerKey" character varying(64);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" ADD "ShootoutScorerSource" character varying(30);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" ADD "ShootoutVideoOffsetSec" integer;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" ADD "ShootoutWinner" character varying(10);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261220185059_AddGameResultShootout', '8.0.0');
    END IF;
END $EF$;
COMMIT;

