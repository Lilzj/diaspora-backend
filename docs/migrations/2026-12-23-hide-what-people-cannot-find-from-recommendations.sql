-- ════════════════════════════════════════════════════════════════════════════════════════════════
-- Tidy the recommendations: only what people can find (23 Dec 2026)
--
-- Optional, and not needed for the deploy. From the release that carries this file, recommendations
-- holds a home, a listing, a job or a guide only while anybody can find it by searching, and what
-- happens to a service that is suspended, closed or archived no longer brings it back. This applies
-- the same rule to the rows that were there before.
--
-- Run it AFTER that deploy. Run before it, some of them come back. Running it again later does no
-- harm.
--
-- Changes only "IsActive" and "ModifiedAt" in recommendations.recommendation_candidates, and deletes
-- nothing. What people can find keeps its place. What is hidden here counts as hidden today: it comes
-- back by itself when people can find it again, and is cleared away after 60 days if they cannot.
-- ════════════════════════════════════════════════════════════════════════════════════════════════

START TRANSACTION;

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsActive" = FALSE, "ModifiedAt" = now()
FROM housing.housing_listings AS home
WHERE candidate.target_type = 'HousingListing'
  AND candidate.target_id = home."Id"
  AND candidate."IsActive"
  AND NOT (
    NOT home."IsDeleted"
    AND home."Status" NOT IN ('Draft', 'Archived')
    AND home."Visibility" = 'Public'
    AND home."ModerationState" IN ('Clear', 'Flagged')
  );

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsActive" = FALSE, "ModifiedAt" = now()
FROM marketplace.marketplace_listings AS listing
WHERE candidate.target_type = 'MarketplaceListing'
  AND candidate.target_id = listing."Id"
  AND candidate."IsActive"
  AND NOT (
    NOT listing."IsDeleted"
    AND listing."Status" NOT IN ('Draft', 'Archived')
    AND listing."Visibility" = 'Public'
    AND listing."ModerationState" IN ('Clear', 'Flagged')
  );

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsActive" = FALSE, "ModifiedAt" = now()
FROM jobs.job_postings AS job
WHERE candidate.target_type = 'Job'
  AND candidate.target_id = job."Id"
  AND candidate."IsActive"
  AND NOT (
    NOT job."IsDeleted"
    AND job."Status" NOT IN ('Draft', 'Archived')
    AND job."Visibility" = 'Public'
    AND job."ModerationState" IN ('Clear', 'Flagged')
  );

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsActive" = FALSE, "ModifiedAt" = now()
FROM guides.guides AS guide
WHERE candidate.target_type = 'Guide'
  AND candidate.target_id = guide."Id"
  AND candidate."IsActive"
  AND NOT (
    NOT guide."IsDeleted"
    AND guide."Status" = 'Published'
    AND guide."Visibility" = 'Public'
    AND guide."ModerationState" IN ('Clear', 'Flagged')
  );

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsActive" = FALSE, "ModifiedAt" = now()
FROM providers.providers AS service
WHERE candidate.target_type = 'Provider'
  AND candidate.target_id = service."Id"
  AND candidate."IsActive"
  AND (
    service."IsDeleted"
    OR service."Status" IN ('Suspended', 'Closed', 'Archived')
  );

COMMIT;
