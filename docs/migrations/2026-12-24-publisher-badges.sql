-- Who published each suggestion, and whether the check on them stands (24 Dec 2026).
--
-- Run this before the backend that goes with it is deployed. Without it nobody is shown any suggestions, because the
-- new backend asks for a column that is not there yet. The backend that is running now goes on as before.
--
-- It adds a column and an empty table. Then it fills in the column for the suggestions that are there already: which
-- landlord, seller, employer or organisation published each of them. Where a suggestion says something else about
-- their check than their own page does, it puts that right. Members see no other difference, and nothing is deleted.
--
-- Run it once more after the deploy, for what was published in between. It can be run as often as you like: what is
-- right already stays as it is.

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

-- What a suggestion says of the check, and the score that belongs to it, where the publisher's own page says otherwise.
-- On the first run that is what was decided after something was published. On the second it is what was decided about
-- something that did not name its publisher yet, so that the new backend could not find it.

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsVerified" = page.is_verified,
    "QualityScore" = CASE candidate.target_type
        WHEN 'HousingListing' THEN CASE WHEN page.is_verified THEN 0.8 ELSE 0.3 END
        WHEN 'MarketplaceListing' THEN CASE WHEN page.is_verified THEN 0.7 ELSE 0.35 END
        WHEN 'Organization' THEN CASE WHEN page.is_verified THEN 0.75 ELSE 0.4 END
        ELSE CASE WHEN page.is_verified THEN 0.7 ELSE 0.4 END
    END
FROM (
    SELECT "Id" AS id, verification_state = 'Verified' AS is_verified FROM housing.housing_landlords
    UNION ALL
    SELECT "Id", verification_state = 'Verified' FROM marketplace.marketplace_sellers
    UNION ALL
    SELECT "Id", verification_state = 'Verified' FROM jobs.job_employer_profiles
    UNION ALL
    SELECT "Id", verification_state = 'Verified' FROM community_life.community_life_organizations
) AS page
WHERE candidate."PublisherId" = page.id
  AND candidate."IsVerified" <> page.is_verified;

COMMIT;
