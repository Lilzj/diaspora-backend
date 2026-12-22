-- ════════════════════════════════════════════════════════════════════════════════════════════════
-- Tidy the recommendations: only events that people can find (22 Dec 2026)
--
-- Optional, and not needed for the deploy. From the release that carries this file, recommendations
-- holds an event only while anybody can find it by searching. This applies the same rule to the rows
-- that were there before. Those of finished events are left out of the recommendations already, and
-- are tidied with the rest.
--
-- Run it AFTER that deploy. Run before it, some of them come back. Running it again later does no
-- harm.
--
-- Changes only recommendations.recommendation_candidates."IsActive", and nothing is deleted. An event
-- that people can find keeps its place. One that is hidden here comes back by itself when it is opened
-- to everybody, or when staff put it back.
-- ════════════════════════════════════════════════════════════════════════════════════════════════

START TRANSACTION;

UPDATE recommendations.recommendation_candidates AS candidate
SET "IsActive" = FALSE
FROM community_life.community_life_events AS event
WHERE candidate.target_type = 'Event'
  AND candidate.target_id = event."Id"
  AND candidate."IsActive"
  AND NOT (
    NOT event."IsDeleted"
    AND event."Status" IN ('Published', 'InProgress')
    AND event."Visibility" = 'Public'
    AND event."ModerationState" IN ('Clear', 'Flagged')
  );

COMMIT;
