-- ════════════════════════════════════════════════════════════════════════════════════════════════
-- Close the member lists of the organisations that already exist (22 Dec 2026)
--
-- Optional, and not needed for the deploy. A new organisation starts with its member list closed
-- from the release that carries this file; those registered before it keep a list every member can
-- read. This closes them too.
--
-- Run it ONCE, AFTER that deploy. Run before it, it misses whatever is registered in between. Run
-- again later, it would also close the lists that owners have opened since.
--
-- Changes only community_life.community_life_organizations.membership_list_public. No membership
-- changes, and nothing is deleted. Whoever runs an organisation still reads its list.
--
-- Why: the list started open, and the app never asked about it, so nobody who registered an
-- organisation in the app had chosen that. One opened on purpose through the API is closed as well.
-- ════════════════════════════════════════════════════════════════════════════════════════════════

START TRANSACTION;

UPDATE community_life.community_life_organizations
SET membership_list_public = FALSE
WHERE membership_list_public;

COMMIT;
