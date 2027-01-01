-- Who a payment from one member to another went to (1 Jan 2027).
--
-- Run this before the backend that goes with it is deployed. Without it nobody can pay, or read a payment of any kind,
-- because the new backend asks for columns that are not there yet. The backend that is running now goes on as before.
--
-- It adds three empty columns and two indexes to the payments. Nothing is changed or deleted, and it can be run as often
-- as you like. Payments from before have nothing in the new columns, which is right: none of them went to a member.

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101161415_DirectPayments') THEN
    ALTER TABLE financial.financial_payment_intents ADD "PayeeAccountId" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101161415_DirectPayments') THEN
    ALTER TABLE financial.financial_payment_intents ADD "PayeeOwnerId" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101161415_DirectPayments') THEN
    ALTER TABLE financial.financial_payment_intents ADD "PayeeOwnerType" character varying(32);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101161415_DirectPayments') THEN
    CREATE INDEX ix_financial_payment_intents_payee ON financial.financial_payment_intents ("PayeeOwnerId", "CreatedAt");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101161415_DirectPayments') THEN
    CREATE INDEX ix_financial_payment_intents_subject ON financial.financial_payment_intents ("SubjectType", "SubjectId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101161415_DirectPayments') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20270101161415_DirectPayments', '10.0.16');
    END IF;
END $EF$;

COMMIT;
