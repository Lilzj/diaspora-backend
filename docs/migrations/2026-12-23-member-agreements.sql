-- Which Terms and which Privacy Policy each member agreed to, and when and where they last said yes or no to news
-- by email.
--
-- Run this before the backend that goes with it is deployed. Without it the new backend cannot read anybody's
-- notification settings. It adds one table and two empty columns and changes no data, so the backend that is
-- running now goes on as before. It can be run twice: the second time it does nothing.

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223065557_MemberAgreements') THEN
    ALTER TABLE notifications.notification_preferences ADD "MarketingChosenAt" timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223065557_MemberAgreements') THEN
    ALTER TABLE notifications.notification_preferences ADD "MarketingChosenIn" character varying(32);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223065557_MemberAgreements') THEN
    CREATE TABLE identity.agreements (
        "Id" uuid NOT NULL,
        "UserId" uuid NOT NULL,
        "Document" character varying(32) NOT NULL,
        "Version" character varying(32) NOT NULL,
        "AgreedAt" timestamp with time zone NOT NULL,
        "Place" character varying(32) NOT NULL,
        CONSTRAINT "PK_agreements" PRIMARY KEY ("Id")
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223065557_MemberAgreements') THEN
    CREATE UNIQUE INDEX ix_agreements_user_document_version ON identity.agreements ("UserId", "Document", "Version");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223065557_MemberAgreements') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261223065557_MemberAgreements', '10.0.16');
    END IF;
END $EF$;
COMMIT;
