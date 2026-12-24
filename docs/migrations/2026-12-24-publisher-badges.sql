-- Who published each suggestion, and whether the check on them stands (24 Dec 2026).
--
-- Run this before the backend that goes with it is deployed. Without it nobody is shown any suggestions, because the
-- new backend asks for a column that is not there yet. The backend that is running now goes on as before.
--
-- It adds a column and an empty table. Then it fills in the column for the suggestions that are there already: which
-- landlord, seller, employer or organisation published each of them. Members see no difference, and nothing is deleted.
--
-- Run it once more after the deploy, for what was published in between. It can be run as often as you like: what is
-- there already stays as it is.

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261224112927_PublisherBadges') THEN
    ALTER TABLE recommendations.recommendation_candidates ADD "PublisherId" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261224112927_PublisherBadges') THEN
    CREATE TABLE recommendations.recommendation_publisher_badges (
        "PublisherId" uuid NOT NULL,
        "IsVerified" boolean NOT NULL,
        "SaidAt" timestamp with time zone NOT NULL,
        CONSTRAINT "PK_recommendation_publisher_badges" PRIMARY KEY ("PublisherId")
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261224112927_PublisherBadges') THEN
    CREATE INDEX ix_recommendation_candidates_publisher ON recommendations.recommendation_candidates ("PublisherId", "IsVerified");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261224112927_PublisherBadges') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261224112927_PublisherBadges', '10.0.16');
    END IF;
END $EF$;

-- Whose check each suggestion is about. This fills in only what is empty.

UPDATE recommendations.recommendation_candidates AS candidate
SET "PublisherId" = home."LandlordId"
FROM housing.housing_listings AS home
WHERE candidate.target_type = 'HousingListing'
  AND candidate.target_id = home."Id"
  AND candidate."PublisherId" IS NULL;

UPDATE recommendations.recommendation_candidates AS candidate
SET "PublisherId" = listing."SellerId"
FROM marketplace.marketplace_listings AS listing
WHERE candidate.target_type = 'MarketplaceListing'
  AND candidate.target_id = listing."Id"
  AND candidate."PublisherId" IS NULL;

UPDATE recommendations.recommendation_candidates AS candidate
SET "PublisherId" = job."EmployerId"
FROM jobs.job_postings AS job
WHERE candidate.target_type = 'Job'
  AND candidate.target_id = job."Id"
  AND candidate."PublisherId" IS NULL;

UPDATE recommendations.recommendation_candidates AS candidate
SET "PublisherId" = candidate.target_id
WHERE candidate.target_type = 'Organization'
  AND candidate."PublisherId" IS NULL;

UPDATE recommendations.recommendation_candidates AS candidate
SET "PublisherId" = event."OrganizationId"
FROM community_life.community_life_events AS event
WHERE candidate.target_type = 'Event'
  AND candidate.target_id = event."Id"
  AND event."OrganizationId" IS NOT NULL
  AND candidate."PublisherId" IS NULL;

COMMIT;
