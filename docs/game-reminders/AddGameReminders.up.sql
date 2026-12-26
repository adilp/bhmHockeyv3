START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261226024738_AddGameReminders') THEN
    SET LOCAL lock_timeout = '5s';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261226024738_AddGameReminders') THEN
    CREATE TABLE "UserGameReminders" (
        "UserId" uuid NOT NULL,
        "Enabled" boolean NOT NULL,
        "DayBefore" boolean NOT NULL,
        "Time" time without time zone NOT NULL,
        "LastSentOn" date,
        "UpdatedAt" timestamp with time zone NOT NULL,
        CONSTRAINT "PK_UserGameReminders" PRIMARY KEY ("UserId"),
        CONSTRAINT "FK_UserGameReminders_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261226024738_AddGameReminders') THEN
    CREATE INDEX "IX_UserGameReminders_Enabled" ON "UserGameReminders" ("Enabled") WHERE "Enabled" = true;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261226024738_AddGameReminders') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261226024738_AddGameReminders', '8.0.0');
    END IF;
END $EF$;
COMMIT;

