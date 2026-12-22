-- ════════════════════════════════════════════════════════════════════════════════════════════════
-- Tidy the recommendations: only organisations that people can find (22 Dec 2026)
--
-- Optional, and not needed for the deploy. From the release that carries this file, recommendations
-- holds an organisation only while people can find it. This applies the same rule to the rows that
-- were there before: drafts, and organisations that are private, unlisted, suspended or archived.
--
-- Run it AFTER that deploy. Run before it, some of them come back. Running it again later does no
-- harm.
--
-- Changes only recommendations.recommendation_candidates."IsActive", and nothing is deleted. An
-- organisation that people can find keeps its place. One that is hidden here comes back by itself
-- when it is published, or opened again.
-- ════════════════════════════════════════════════════════════════════════════════════════════════

START TRANSACTION;

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsActive" = FALSE
FROM community_life.community_life_organizations AS organization
WHERE candidate.target_type = 'Organization'
  AND candidate.target_id = organization."Id"
  AND candidate."IsActive"
  AND NOT (
    NOT organization."IsDeleted"
    AND organization."Status" IN ('Published', 'Active')
    AND organization."Visibility" IN ('Public', 'MembersOnly')
    AND organization."ModerationState" IN ('Clear', 'Flagged')
  );

COMMIT;
