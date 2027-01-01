-- What it costs to come to an event (1 Jan 2027).
--
-- Run this before the backend that goes with it is deployed. Without it no event can be read, because the new backend
-- asks for columns that are not there yet. The backend that is running now goes on as before.
--
-- It adds two empty columns to the events and two to the series of events. Nothing is changed or deleted, and it can be
-- run as often as you like. Every event from before keeps what it said: free, or paid for at the door.

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101175230_EventEntryPrice') THEN
    ALTER TABLE community_life.community_life_events ADD entry_currency character varying(3);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101175230_EventEntryPrice') THEN
    ALTER TABLE community_life.community_life_events ADD entry_price numeric(18,4);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101175230_EventEntryPrice') THEN
    ALTER TABLE community_life.community_life_event_series ADD entry_currency character varying(3);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101175230_EventEntryPrice') THEN
    ALTER TABLE community_life.community_life_event_series ADD entry_price numeric(18,4);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20270101175230_EventEntryPrice') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20270101175230_EventEntryPrice', '10.0.16');
    END IF;
END $EF$;

COMMIT;
