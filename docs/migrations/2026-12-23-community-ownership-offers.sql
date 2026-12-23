-- A community has one open offer to hand it over, at most.
--
-- Run this before the backend that goes with it is deployed. It adds one unique index and changes no data.
--
-- If a community has two open offers, it stops at the first block and changes nothing. These are they:
--
--   SELECT "CommunityId", "Id", "OfferedTo", "OfferedAt", "ExpiresAt"
--   FROM community_programme.community_ownership_transfers AS offer
--   WHERE "Status" = 'Offered' AND 1 < (
--       SELECT count(*) FROM community_programme.community_ownership_transfers AS same
--       WHERE same."CommunityId" = offer."CommunityId" AND same."Status" = 'Offered')
--   ORDER BY "CommunityId", "OfferedAt";
--
-- This takes back all but the newest of each, as an owner would, and nobody is told. Then run this file again:
--
--   UPDATE community_programme.community_ownership_transfers AS older
--   SET "Status" = 'Withdrawn', "RespondedAt" = now()
--   WHERE older."Status" = 'Offered' AND EXISTS (
--       SELECT 1 FROM community_programme.community_ownership_transfers AS newer
--       WHERE newer."CommunityId" = older."CommunityId" AND newer."Status" = 'Offered'
--         AND (newer."OfferedAt", newer."Id") > (older."OfferedAt", older."Id"));

START TRANSACTION;

DO $EF$
BEGIN
    IF EXISTS(
        SELECT 1 FROM community_programme.community_ownership_transfers
        WHERE "Status" = 'Offered'
        GROUP BY "CommunityId"
        HAVING count(*) > 1) THEN
    RAISE EXCEPTION 'A community has two open offers to hand it over. Nothing was changed. The top of this file says what to do.';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223004002_CommunityOwnershipOffers') THEN
    CREATE UNIQUE INDEX ix_community_ownership_transfers_open ON community_programme.community_ownership_transfers ("CommunityId") WHERE "Status" = 'Offered';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223004002_CommunityOwnershipOffers') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261223004002_CommunityOwnershipOffers', '10.0.16');
    END IF;
END $EF$;
COMMIT;

