START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222183810_OrganizationInvitationLinks') THEN
    CREATE TABLE community_life.community_life_invitation_links (
        "Id" uuid NOT NULL,
        "OrganizationId" uuid NOT NULL,
        "CodeHash" character varying(64) NOT NULL,
        "CreatedByUserId" uuid NOT NULL,
        "Label" character varying(100),
        "ExpiresAt" timestamp with time zone NOT NULL,
        "UsedAt" timestamp with time zone,
        "UsedByUserId" uuid,
        "CancelledAt" timestamp with time zone,
        "Revision" integer NOT NULL,
        "CreatedAt" timestamp with time zone NOT NULL,
        "CreatedBy" text,
        "ModifiedAt" timestamp with time zone,
        "ModifiedBy" text,
        CONSTRAINT "PK_community_life_invitation_links" PRIMARY KEY ("Id")
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222183810_OrganizationInvitationLinks') THEN
    CREATE UNIQUE INDEX ix_community_life_invitation_links_code ON community_life.community_life_invitation_links ("CodeHash");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222183810_OrganizationInvitationLinks') THEN
    CREATE INDEX ix_community_life_invitation_links_expires_at ON community_life.community_life_invitation_links ("ExpiresAt");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222183810_OrganizationInvitationLinks') THEN
    CREATE INDEX ix_community_life_invitation_links_organization ON community_life.community_life_invitation_links ("OrganizationId", "CreatedAt");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261222183810_OrganizationInvitationLinks') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261222183810_OrganizationInvitationLinks', '10.0.16');
    END IF;
END $EF$;
COMMIT;

