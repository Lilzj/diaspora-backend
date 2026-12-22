START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222175201_OrganizationOwnershipOffers') THEN
    CREATE TABLE community_life.community_life_ownership_offers (
        "Id" uuid NOT NULL,
        "OrganizationId" uuid NOT NULL,
        "OfferedBy" uuid NOT NULL,
        "OfferedTo" uuid NOT NULL,
        "Message" character varying(1000),
        "OfferedAt" timestamp with time zone NOT NULL,
        "ExpiresAt" timestamp with time zone NOT NULL,
        "Status" character varying(32) NOT NULL,
        "AnsweredAt" timestamp with time zone,
        "DeclineReason" character varying(1000),
        "CreatedAt" timestamp with time zone NOT NULL,
        "CreatedBy" text,
        "ModifiedAt" timestamp with time zone,
        "ModifiedBy" text,
        CONSTRAINT "PK_community_life_ownership_offers" PRIMARY KEY ("Id")
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222175201_OrganizationOwnershipOffers') THEN
    CREATE INDEX ix_community_life_ownership_offers_latest ON community_life.community_life_ownership_offers ("OrganizationId", "OfferedAt");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222175201_OrganizationOwnershipOffers') THEN
    CREATE UNIQUE INDEX ix_community_life_ownership_offers_open ON community_life.community_life_ownership_offers ("OrganizationId") WHERE "Status" = 'Offered';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222175201_OrganizationOwnershipOffers') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261222175201_OrganizationOwnershipOffers', '10.0.16');
    END IF;
END $EF$;
COMMIT;

