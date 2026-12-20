START TRANSACTION;


DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" DROP COLUMN "ShootoutScorerPlayerKey";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" DROP COLUMN "ShootoutScorerSource";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" DROP COLUMN "ShootoutVideoOffsetSec";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    ALTER TABLE "GameResults" DROP COLUMN "ShootoutWinner";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261220185059_AddGameResultShootout') THEN
    DELETE FROM "__EFMigrationsHistory"
    WHERE "MigrationId" = '20261220185059_AddGameResultShootout';
    END IF;
END $EF$;
COMMIT;

