START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    SET LOCAL lock_timeout = '5s';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    CREATE TABLE "LeagueSubRequests" (
        "Id" uuid NOT NULL,
        "EventId" uuid NOT NULL,
        "TeamId" uuid NOT NULL,
        "UserId" uuid NOT NULL,
        "Position" character varying(10) NOT NULL,
        "Status" character varying(20) NOT NULL,
        "RequestedByUserId" uuid NOT NULL,
        "RequestedAt" timestamp with time zone NOT NULL,
        "DecidedByUserId" uuid,
        "DecidedAt" timestamp with time zone,
        CONSTRAINT "PK_LeagueSubRequests" PRIMARY KEY ("Id"),
        CONSTRAINT "FK_LeagueSubRequests_Events_EventId" FOREIGN KEY ("EventId") REFERENCES "Events" ("Id") ON DELETE CASCADE,
        CONSTRAINT "FK_LeagueSubRequests_LeagueTeams_TeamId" FOREIGN KEY ("TeamId") REFERENCES "LeagueTeams" ("Id") ON DELETE RESTRICT,
        CONSTRAINT "FK_LeagueSubRequests_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    CREATE INDEX "IX_LeagueSubRequests_EventId_Status" ON "LeagueSubRequests" ("EventId", "Status");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    CREATE UNIQUE INDEX "IX_LeagueSubRequests_OnePendingPerPlayer" ON "LeagueSubRequests" ("EventId", "UserId") WHERE "Status" = 'Pending';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    CREATE INDEX "IX_LeagueSubRequests_TeamId" ON "LeagueSubRequests" ("TeamId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    CREATE INDEX "IX_LeagueSubRequests_UserId" ON "LeagueSubRequests" ("UserId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225030515_AddLeagueSubRequests') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261225030515_AddLeagueSubRequests', '8.0.0');
    END IF;
END $EF$;
COMMIT;

