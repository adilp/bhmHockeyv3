START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    SET LOCAL lock_timeout = '5s';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" ADD "EnableRosterPositions" boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" ADD "RollOverCaptains" boolean NOT NULL DEFAULT TRUE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" ADD "RollOverRosters" boolean NOT NULL DEFAULT TRUE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" ADD "RollOverTeams" boolean NOT NULL DEFAULT TRUE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" ADD "SeasonLengthGames" integer;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    ALTER TABLE "Organizations" ADD "Type" character varying(20) NOT NULL DEFAULT 'Pickup';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE TABLE "LeagueSeasons" (
        "Id" uuid NOT NULL,
        "OrganizationId" uuid NOT NULL,
        "Name" character varying(100) NOT NULL,
        "StartDate" date NOT NULL,
        "LengthGames" integer NOT NULL,
        "Status" character varying(20) NOT NULL,
        "CreatedByUserId" uuid NOT NULL,
        "CreatedAt" timestamp with time zone NOT NULL,
        "UpdatedAt" timestamp with time zone NOT NULL,
        "ArchivedAt" timestamp with time zone,
        CONSTRAINT "PK_LeagueSeasons" PRIMARY KEY ("Id"),
        CONSTRAINT "FK_LeagueSeasons_Organizations_OrganizationId" FOREIGN KEY ("OrganizationId") REFERENCES "Organizations" ("Id") ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE TABLE "LeagueTeams" (
        "Id" uuid NOT NULL,
        "SeasonId" uuid NOT NULL,
        "Name" character varying(50) NOT NULL,
        "Color" character varying(7) NOT NULL,
        "CaptainUserId" uuid,
        "AlternateCaptainUserId" uuid,
        "CreatedAt" timestamp with time zone NOT NULL,
        "UpdatedAt" timestamp with time zone NOT NULL,
        CONSTRAINT "PK_LeagueTeams" PRIMARY KEY ("Id"),
        CONSTRAINT "FK_LeagueTeams_LeagueSeasons_SeasonId" FOREIGN KEY ("SeasonId") REFERENCES "LeagueSeasons" ("Id") ON DELETE CASCADE,
        CONSTRAINT "FK_LeagueTeams_Users_AlternateCaptainUserId" FOREIGN KEY ("AlternateCaptainUserId") REFERENCES "Users" ("Id") ON DELETE SET NULL,
        CONSTRAINT "FK_LeagueTeams_Users_CaptainUserId" FOREIGN KEY ("CaptainUserId") REFERENCES "Users" ("Id") ON DELETE SET NULL
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE TABLE "LeagueTeamMembers" (
        "Id" uuid NOT NULL,
        "TeamId" uuid NOT NULL,
        "SeasonId" uuid NOT NULL,
        "UserId" uuid NOT NULL,
        "AddedByUserId" uuid NOT NULL,
        "AddedAt" timestamp with time zone NOT NULL,
        "SeasonPaidAt" timestamp with time zone,
        "SeasonPaidMarkedByUserId" uuid,
        CONSTRAINT "PK_LeagueTeamMembers" PRIMARY KEY ("Id"),
        CONSTRAINT "FK_LeagueTeamMembers_LeagueSeasons_SeasonId" FOREIGN KEY ("SeasonId") REFERENCES "LeagueSeasons" ("Id") ON DELETE RESTRICT,
        CONSTRAINT "FK_LeagueTeamMembers_LeagueTeams_TeamId" FOREIGN KEY ("TeamId") REFERENCES "LeagueTeams" ("Id") ON DELETE CASCADE,
        CONSTRAINT "FK_LeagueTeamMembers_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE UNIQUE INDEX "IX_LeagueSeasons_OneCurrentPerOrganization" ON "LeagueSeasons" ("OrganizationId") WHERE "Status" = 'Current';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE INDEX "IX_LeagueSeasons_OrganizationId_Status" ON "LeagueSeasons" ("OrganizationId", "Status");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE UNIQUE INDEX "IX_LeagueTeamMembers_SeasonId_UserId" ON "LeagueTeamMembers" ("SeasonId", "UserId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE INDEX "IX_LeagueTeamMembers_TeamId" ON "LeagueTeamMembers" ("TeamId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE INDEX "IX_LeagueTeamMembers_UserId" ON "LeagueTeamMembers" ("UserId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE INDEX "IX_LeagueTeams_AlternateCaptainUserId" ON "LeagueTeams" ("AlternateCaptainUserId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE INDEX "IX_LeagueTeams_CaptainUserId" ON "LeagueTeams" ("CaptainUserId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    CREATE UNIQUE INDEX "IX_LeagueTeams_SeasonId_Name" ON "LeagueTeams" ("SeasonId", "Name");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261225024804_AddLeagues') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261225024804_AddLeagues', '8.0.0');
    END IF;
END $EF$;
COMMIT;

