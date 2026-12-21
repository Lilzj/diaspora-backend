START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221063413_AccountDeletionSchedule') THEN
    ALTER TABLE identity.users ADD "DeletionScheduledFor" timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221063413_AccountDeletionSchedule') THEN
    CREATE INDEX ix_users_deletion_scheduled_for ON identity.users ("DeletionScheduledFor") WHERE "DeletionScheduledFor" IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221063413_AccountDeletionSchedule') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261221063413_AccountDeletionSchedule', '10.0.16');
    END IF;
END $EF$;
COMMIT;

