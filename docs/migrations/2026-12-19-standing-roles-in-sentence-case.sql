-- ════════════════════════════════════════════════════════════════════════════════════════════════
-- Country standing roles in sentence case (the server's words, 19 Dec 2026)
--
-- Idempotent: safe to run more than once, and safe before or after the deploy that ships the new
-- words. Changes only trust.country_standings."Role", a display string. No points, level, date or
-- verification changes, and nothing is deleted.
--
-- Why: the owner chose sentence case for every title and label a member reads (17 Dec 2026), and
-- the app's own level labels already read "Verified resident", "Trusted contributor". The Trust
-- Centre drew the standing's stored role beside them as "Verified Resident". CountryStanding writes
-- its role only when the standing changes, so a row written before this release would keep the old
-- words until the member's standing next moves. This moves them now.
--
-- Each new value must be byte-for-byte a role CountryStanding writes in C#
-- (src/Diaspora.Modules.Trust/Domain/StandingRoles.cs); StandingRolesTests reads this file and
-- holds it to that list. A role that is none of the six old words is left alone.
-- ════════════════════════════════════════════════════════════════════════════════════════════════

START TRANSACTION;

UPDATE trust.country_standings
SET "Role" = CASE "Role"
        WHEN 'Diaspora Member'      THEN 'Diaspora member'
        WHEN 'Verified Resident'    THEN 'Verified resident'
        WHEN 'Trusted Contributor'  THEN 'Trusted contributor'
        WHEN 'Community Expert'     THEN 'Community expert'
        WHEN 'Community Ambassador' THEN 'Community ambassador'
        WHEN 'Former Resident'      THEN 'Former resident'
    END
WHERE "Role" IN (
    'Diaspora Member',
    'Verified Resident',
    'Trusted Contributor',
    'Community Expert',
    'Community Ambassador',
    'Former Resident');

COMMIT;
