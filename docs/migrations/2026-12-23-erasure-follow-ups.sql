-- When the platform goes back to a deleted account for what it kept for a while, and which addresses and phone
-- numbers nobody may open an account with for now.
--
-- Run this before the backend that goes with it is deployed. Without it nobody can sign up or change their email
-- address or phone number, because the new backend looks in the second table first, and no account that is due to be
-- deleted can be. It adds two empty tables and changes no data, so the backend that is running now goes on as before.
-- It can be run twice: the second time it does nothing.

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223193631_ErasureFollowUps') THEN
    CREATE TABLE identity.banned_contacts (
        "Fingerprint" character varying(64) NOT NULL,
        "Kind" character varying(16) NOT NULL,
        "EndsOn" date NOT NULL,
        CONSTRAINT "PK_banned_contacts" PRIMARY KEY ("Fingerprint")
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223193631_ErasureFollowUps') THEN
    CREATE TABLE identity.erasure_follow_ups (
        "UserId" uuid NOT NULL,
        "Kind" character varying(32) NOT NULL,
        "DueAt" timestamp with time zone NOT NULL,
        CONSTRAINT "PK_erasure_follow_ups" PRIMARY KEY ("UserId", "Kind")
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223193631_ErasureFollowUps') THEN
    CREATE INDEX ix_erasure_follow_ups_due ON identity.erasure_follow_ups ("DueAt");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223193631_ErasureFollowUps') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261223193631_ErasureFollowUps', '10.0.16');
    END IF;
END $EF$;

COMMIT;
