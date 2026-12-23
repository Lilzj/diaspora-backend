-- ════════════════════════════════════════════════════════════════════════════════════════════════
-- Finish the checks that were approved only in part (23 Dec 2026)
--
-- Optional, and not needed for the deploy. Until the release that carries this file, "approve part"
-- gave a member everything an approval gives: the badge, the points, the Verified status and the
-- message "Verification approved". From then on it gives nothing until the rest is approved.
--
-- Whoever was approved in part before that keeps what they were given. Their case still reads
-- PartiallyApproved, though, and the new code takes that to mean they were given nothing. Trust would
-- not count it among their approved checks, and withdrawing it would take nothing back. This makes the
-- case say what they were told.
--
-- Run it AFTER that deploy. Run before it, it misses a case that is approved in part in between. It is
-- safe to run again.
--
-- Changes only the "Status" of those cases. Nobody is told anything. A case approved in part after the
-- deploy is never touched: it always holds the reviewer's words, and the old ones never do.
--
-- To see first whether there are any:
--
--   SELECT "Type", count(*)
--   FROM trust.verification_requests
--   WHERE "Status" = 'PartiallyApproved' AND "RejectionDetails" IS NULL
--   GROUP BY "Type";
-- ════════════════════════════════════════════════════════════════════════════════════════════════

START TRANSACTION;

UPDATE trust.verification_requests
SET "Status" = 'Approved'
WHERE "Status" = 'PartiallyApproved'
  AND "RejectionDetails" IS NULL;

COMMIT;
