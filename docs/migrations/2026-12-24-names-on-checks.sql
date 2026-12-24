-- The name that each check was sent under (24 Dec 2026).
--
-- Run this before the backend that goes with it is deployed. Without it nobody can send a check or read one, because the
-- new backend asks for a column that is not there yet. The backend that is running now goes on as before.
--
-- It adds one empty column. Nothing is changed or deleted, and it can be run as often as you like. Checks from before
-- have no name in it: nobody can say any more which one their reviewer read.

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261224162500_VerificationSubjectNames') THEN
    ALTER TABLE trust.verification_requests ADD "SubjectName" character varying(500);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261224162500_VerificationSubjectNames') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261224162500_VerificationSubjectNames', '10.0.16');
    END IF;
END $EF$;

COMMIT;
