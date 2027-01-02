namespace Diaspora.Modules.Notifications.Catalog.Rules;

/// <summary>
/// The template keys the platform ships with.
/// <para>
/// Constants so a rule and a template seed cannot disagree about a string. A rule naming a template
/// nobody published logs loudly at dispatch time and sends nothing — which is recoverable, and much
/// better caught here at compile time.
/// </para>
/// </summary>
public static class NotificationTemplateKeys
{
    /// <summary>
    /// A check on something the member runs or does was approved. Reworded on 23 Dec 2026, when a check on the member,
    /// their phone number and their address each got words of their own. New key: the seeder never updates.
    /// </summary>
    public const string VerificationApproved = "trust.verification.approved.v2";
    public const string MemberVerified = "trust.verification.member-verified";
    public const string PhoneConfirmed = "trust.verification.phone-confirmed";
    public const string EmailConfirmed = "trust.verification.email-confirmed";

    /// <summary>Part of a check was approved (23 Dec 2026), which gives nothing until the rest is.</summary>
    public const string VerificationApprovedInPart = "trust.verification.approved-in-part";
    public const string VerificationRejected = "trust.verification.rejected";

    /// <summary>The rejection with its reason and the reviewer's words (7 Nov 2026). New key: the seeder never updates.</summary>
    public const string VerificationRejectedWithReason = "trust.verification.rejected.v2";
    public const string VerificationExpired = "trust.verification.expired";
    public const string VerificationRevoked = "trust.verification.revoked";

    /// <summary>The revocation with its reason (7 Nov 2026). New key: the seeder never updates.</summary>
    public const string VerificationRevokedWithReason = "trust.verification.revoked.v2";
    public const string TrustLevelChanged = "trust.level.changed";
    public const string BadgeAwarded = "trust.badge.awarded";

    public const string Welcome = "platform.welcome";

    /// <summary>
    /// The daily or weekly push that stands for several messages (22 Dec 2026). No rule names it, because
    /// no event asks for it: <c>DigestPushWriter</c> does.
    /// </summary>
    public const string Digest = "platform.digest";

    public const string AccessStateChanged = "security.access.changed";

    /// <summary>
    /// The account notice with the reason and the end date (7 Nov 2026). A new key, because the
    /// seeder never updates a template that already exists.
    /// </summary>
    public const string AccessStateChangedWithReason = "security.access.changed.v2";

    /// <summary>A member's platform role changed, with the reason given (7 Nov 2026).</summary>
    public const string RoleChanged = "security.role.changed";

    /// <summary>
    /// Signing in to a member's account was paused after repeated wrong passwords (7 Dec 2026). The
    /// sign-in screen cannot say so; this is how the owner hears it.
    /// </summary>
    public const string SignInPaused = "security.sign-in.paused";

    public const string JobApplicationReceived = "jobs.application.received";

    /// <summary>The employer side of an application. Possible only since B13.1.</summary>
    public const string JobApplicationForEmployer = "jobs.application.new";

    public const string JobShortlisted = "jobs.application.shortlisted";
    public const string JobInterviewScheduled = "jobs.interview.scheduled";

    /// <summary>
    /// The day before an interview, its day counted from the day it is read (19 Dec 2026). A new key,
    /// because the seeder never updates a template that already exists: v1 said "Interview tomorrow"
    /// to a member who booked one for later the same day. Its row stays, sent by nothing.
    /// </summary>
    public const string JobInterviewReminder = "jobs.interview.reminder.v2";
    public const string JobOfferExtended = "jobs.offer.extended";
    public const string JobOfferReminder = "jobs.offer.reminder";

    /// <summary>An interview still to come was called off, for the candidate. 22 Dec 2026.</summary>
    public const string JobInterviewCancelled = "jobs.interview.cancelled";

    /// <summary>The same, for the employer, when it was the candidate who called it off.</summary>
    public const string JobInterviewCancelledByCandidate = "jobs.interview.cancelled.by-candidate";

    /// <summary>A candidate withdrew. For the employer.</summary>
    public const string JobApplicationWithdrawn = "jobs.application.withdrawn";

    /// <summary>An application ended because the employer itself closed. For the candidate.</summary>
    public const string JobApplicationEmployerClosed = "jobs.application.employer-closed";

    /// <summary>An offer the candidate could still have answered was taken back.</summary>
    public const string JobOfferWithdrawn = "jobs.offer.withdrawn";

    public const string MarketplaceOfferReceived = "marketplace.offer.received";
    public const string MarketplaceOfferAccepted = "marketplace.offer.accepted";
    public const string MarketplaceReservationConfirmed = "marketplace.reservation.confirmed";

    /// <summary>A buyer took back their offer. For the seller. 22 Dec 2026.</summary>
    public const string MarketplaceOfferWithdrawn = "marketplace.offer.withdrawn";

    /// <summary>The item went to somebody else while an offer on it was still open. For the buyer.</summary>
    public const string MarketplaceOfferItemSold = "marketplace.offer.item-sold";

    /// <summary>An offer ended because the seller closed their account. For the buyer.</summary>
    public const string MarketplaceOfferSellerClosed = "marketplace.offer.seller-closed";

    /// <summary>A seller called off a reservation. For the buyer.</summary>
    public const string MarketplaceReservationCancelled = "marketplace.reservation.cancelled";

    /// <summary>The same, for the seller, when it was the buyer who called it off.</summary>
    public const string MarketplaceReservationCancelledByBuyer = "marketplace.reservation.cancelled.by-buyer";

    /// <summary>A reservation ended because the seller closed their account. For the buyer.</summary>
    public const string MarketplaceReservationSellerClosed = "marketplace.reservation.seller-closed";

    public const string HousingViewingScheduled = "housing.viewing.scheduled";

    /// <summary>
    /// Three hours before a viewing, its day counted from the day it is read (19 Dec 2026). A new
    /// key, because the seeder never updates a template that already exists: v1 said "Viewing today"
    /// the evening before a viewing at 01:00. Its row stays, sent by nothing.
    /// </summary>
    public const string HousingViewingReminder = "housing.viewing.reminder.v2";

    /// <summary>A viewing still to come was called off, for the seeker. 22 Dec 2026.</summary>
    public const string HousingViewingCancelled = "housing.viewing.cancelled";

    /// <summary>The same, for the landlord, when it was the seeker who called it off.</summary>
    public const string HousingViewingCancelledBySeeker = "housing.viewing.cancelled.by-seeker";

    /// <summary>The landlord turned down a request before any time was agreed. For the seeker.</summary>
    public const string HousingViewingRequestDeclined = "housing.viewing.request.declined";

    /// <summary>The seeker took back a request before any time was agreed. For the landlord.</summary>
    public const string HousingViewingRequestWithdrawn = "housing.viewing.request.withdrawn";

    /// <summary>A request ended because the landlord closed their account. For the seeker.</summary>
    public const string HousingViewingRequestLandlordClosed = "housing.viewing.request.landlord-closed";
    public const string HousingReservationConfirmed = "housing.reservation.confirmed";
    public const string HousingReservationCancelled = "housing.reservation.cancelled";

    /// <summary>A seeker took back their request for a home. For the landlord. 22 Dec 2026.</summary>
    public const string HousingReservationWithdrawn = "housing.reservation.withdrawn";

    /// <summary>A request for a home ended because the landlord closed their account. For the seeker.</summary>
    public const string HousingReservationLandlordClosed = "housing.reservation.landlord-closed";
    public const string HousingLandlordVerified = "housing.landlord.verified";

    public const string EventRsvpConfirmed = "events.rsvp.confirmed";

    /// <summary>The organizer side of an RSVP. Possible only since B13.1.</summary>
    public const string EventRsvpForOrganizer = "events.rsvp.received";

    public const string EventCheckedIn = "events.checkin.recorded";

    /// <summary>
    /// Their request to join was approved. Since 24 Dec 2026 it goes to nobody else, and names the
    /// organization. New key: the seeder never updates.
    /// </summary>
    public const string OrganizationMembershipApproved = "organizations.membership.approved.v2";

    /// <summary>
    /// An administrator brought them back after a removal — 22 Dec 2026. Names the organization since
    /// 24 Dec 2026. New key: the seeder never updates.
    /// </summary>
    public const string OrganizationMembershipRestored = "organizations.membership.restored.v2";

    // ── Community Life, B13.3 ────────────────────────────────────────────
    //
    // The frontend's Phase 12 register named sixteen types the client already routes and tested.
    // These are the ones a published contract can actually drive: every other name on that list
    // describes a subject this platform does not have — a poll that closes, a fundraising campaign
    // with a milestone, a volunteer assignment — and a template for a fact nobody publishes is a
    // row in a table that never renders. What is missing and why is in the B13.3 report.

    /// <summary>The event is off. To everybody holding a live response.</summary>
    public const string EventCancelled = "events.cancelled";

    /// <summary>The event moved. To everybody holding a live response.</summary>
    public const string EventRescheduled = "events.rescheduled";

    /// <summary>Something material about the event changed — the place, the time, the name.</summary>
    public const string EventUpdated = "events.updated";

    /// <summary>
    /// The day before, scheduled against the start the RSVP contract now carries — B13.3. v2 (19 Dec
    /// 2026) names the start as a date: v1 said "is tomorrow", which a reply within the day or quiet
    /// hours past midnight made false. A new key, because the seeder never updates a template that
    /// already exists; the v1 row stays, sent by nothing.
    /// </summary>
    public const string EventReminder = "events.reminder.v2";

    /// <summary>A membership lapsed because its renewal window passed.</summary>
    public const string OrganizationMembershipLapsed = "organizations.membership.lapsed";

    // ── Joining and running an organization, 22 Dec 2026 ─────────────────

    /// <summary>Somebody is waiting to be let in. To the administrators and owners.</summary>
    public const string OrganizationRequestsWaiting = "organizations.requests.waiting";

    /// <summary>A request was declined, and no reason was shared.</summary>
    public const string OrganizationRequestDeclined = "organizations.request.declined";

    /// <summary>A request was declined, with the organization's own words.</summary>
    public const string OrganizationRequestDeclinedWithReason = "organizations.request.declined.reason";

    public const string OrganizationInvitationReceived = "organizations.invitation.received";

    /// <summary>A bigger role, short of owning it.</summary>
    public const string OrganizationRoleRaised = "organizations.role.raised";

    /// <summary>An owner asked a member to take the organization over. To that member.</summary>
    public const string OrganizationOwnershipOffered = "organizations.ownership.offered";

    /// <summary>They said yes. To the owner who asked, who is now an administrator.</summary>
    public const string OrganizationOwnershipAccepted = "organizations.ownership.accepted";

    /// <summary>They said no. To the owner who asked, who still is.</summary>
    public const string OrganizationOwnershipDeclined = "organizations.ownership.declined";

    // ── Community Programme, B18 ─────────────────────────────────────────
    //
    // Six of the eight types B13.3 recorded as "waiting on a subject the platform does not have".
    // B18 supplies four of those subjects — a programme membership, a volunteer application, a
    // volunteer assignment and confirmed hours — and these are the templates that make the waiting
    // types real rather than nominal.
    //
    // **The four that still wait are the campaign's**: campaign.update, campaign.milestone,
    // poll.closing and poll.result. The first two need B15.1's campaign; the last two need a
    // scheduled reminder against a poll's closing moment, which is a sweep B18 deliberately did not
    // grow — a notification for a poll that has not closed yet is a different feature from a poll.
    // Both are recorded in the Wave 5 report rather than left as an absence somebody rediscovers.

    /// <summary>An organisation accepted a membership application.</summary>
    public const string ProgrammeMembershipApproved = "communities.membership.approved";

    /// <summary>An organisation refused one. Carries the organisation's own words.</summary>
    public const string ProgrammeMembershipRejected = "communities.membership.rejected";

    /// <summary>A membership entered its renewal window. Still grants benefits; still needs renewing.</summary>
    public const string ProgrammeMembershipRenewalDue = "communities.membership.renewal-due";

    /// <summary>A membership passed its expiry. The member may rejoin.</summary>
    public const string ProgrammeMembershipExpired = "communities.membership.expired";

    /// <summary>A volunteer application was approved, refused, waitlisted or called off.</summary>
    public const string VolunteerApplicationDecided = "communities.volunteer.application.decided";

    /// <summary>An approved volunteer was placed on a shift.</summary>
    public const string VolunteerAssignmentCreated = "communities.volunteer.assignment.created";

    /// <summary>A volunteer with a shift still to come will not be coming. For whoever posted the work.</summary>
    public const string VolunteerAssignmentWithdrawn = "communities.volunteer.assignment.withdrawn";

    /// <summary>An organiser confirmed the hours worked. A receipt, and the credential behind it.</summary>
    public const string VolunteerHoursConfirmed = "communities.volunteer.hours.confirmed";

    // ── Closing a community, and handing one over ────────────────────────
    //
    // Two things an owner sets in motion and then stops watching a screen for: asking Diaspora to
    // close the community, and asking somebody who already helps run it to take it over. Both are
    // answered elsewhere — by an administrator reading a queue, or by the person who was asked —
    // hours or days later. Every key below exists because the person waiting is owed the answer
    // rather than left to find it.

    /// <summary>Diaspora agreed to close a community. Names the day it closes.</summary>
    public const string CommunityClosureApproved = "communities.closure.approved";

    /// <summary>Diaspora refused to. Carries the administrator's own words.</summary>
    public const string CommunityClosureRefused = "communities.closure.refused";

    /// <summary>The wait ran out on an approved request and the community is closed.</summary>
    public const string CommunityClosed = "communities.closed";

    /// <summary>Somebody was asked to take a community on. Names the day the offer lapses.</summary>
    public const string CommunityOwnershipOffered = "communities.ownership.offered";

    /// <summary>The person asked said yes. To the owner who asked.</summary>
    public const string CommunityOwnershipAccepted = "communities.ownership.accepted";

    /// <summary>The person asked said no. Carries their words, when they gave any.</summary>
    public const string CommunityOwnershipDeclined = "communities.ownership.declined";

    public const string CommunityMention = "community.mention";
    public const string CommunityReply = "community.reply";
    public const string CommunityComment = "community.comment";
    public const string CommunityReaction = "community.reaction";
    public const string CommunityModeration = "moderation.decision";

    /// <summary>The community moderation notice with the reason (7 Nov 2026). New key: the seeder never updates.</summary>
    public const string CommunityModerationWithReason = "moderation.decision.v2";

    public const string GuideFeatured = "guides.featured";

    /// <summary>A member you follow published a guide. 20 Oct 2026.</summary>
    public const string FollowedAuthorGuidePublished = "following.guide.published";
    public const string KnowledgeGuideFeatured = "learning.guide.featured";
    public const string LearningPathUpdated = "learning.path.updated";

    public const string OfficialNoticePublished = "intelligence.notice.published";

    public const string ProviderReviewPublished = "provider.review.published";
    public const string ProviderRecommendationPublished = "provider.recommendation.published";

    /// <summary>The owner side of both. Possible only since B13.1.</summary>
    public const string ProviderReviewReceived = "provider.review.received";

    public const string ProviderRecommendationReceived = "provider.recommendation.received";

    // ── Financial (B15), routed by PSR-1.1 ───────────────────────────────
    //
    // The `billing` category has existed since B13 and nothing routed to it until now. These are the
    // six contracts B15's own event catalogue named as "what B13 would most obviously act on", plus
    // the two placement contracts and the wallet freeze — every one of them a fact a member is
    // entitled to hear about their own money.

    public const string PaymentFailed = "billing.payment.failed";
    public const string RefundIssued = "billing.refund.issued";
    public const string SubscriptionActivated = "billing.subscription.activated";
    public const string SubscriptionEnded = "billing.subscription.ended";
    public const string PlacementActivated = "billing.placement.activated";

    /// <summary>A placement that ends in a few days (1 Jan 2027).</summary>
    public const string PlacementEnding = "billing.placement.ending";
    public const string PlacementEnded = "billing.placement.ended";

    /// <summary>A placement that was paid for and ended before its first day (24 Dec 2026).</summary>
    public const string PlacementNotStarted = "billing.placement.not-started";

    /// <summary>A placement that ended because staff took down what it promoted, and that stands (1 Jan 2027).</summary>
    public const string PlacementForfeited = "billing.placement.forfeited";
    public const string DonationReceipt = "billing.donation.receipt";
    public const string ContributionReceipt = "billing.contribution.receipt";
    public const string WalletStatusChanged = "billing.wallet.status";

    // ── Money due process (7 Nov 2026) ───────────────────────────────────

    /// <summary>
    /// The wallet notice with the reason in the push line too, and what the member can do. A new
    /// key, because the seeder never updates a template that already exists.
    /// </summary>
    public const string WalletStatusChangedWithReason = "billing.wallet.status.v2";

    /// <summary>The member a refund took money back from. Until now only the payer was told.</summary>
    public const string RefundPayee = "billing.refund.payee";

    /// <summary>A staff answer to a member's refund request, with the note. Nobody was told before.</summary>
    public const string RefundRequestDecided = "billing.refund-request.decided";

    // ── From one member's wallet into another's (1 Jan 2027) ─────────────

    /// <summary>Another member paid, and the money is in the wallet.</summary>
    public const string DirectPaymentReceived = "billing.direct-payment.received";

    /// <summary>The receipt for paying another member.</summary>
    public const string DirectPaymentSent = "billing.direct-payment.sent";

    /// <summary>What was paid to another member is back in the wallet, whole or in part.</summary>
    public const string DirectPaymentReturned = "billing.direct-payment.returned";

    /// <summary>Somebody who paid this member asks for the money back.</summary>
    public const string DirectPaymentAskedBack = "billing.direct-payment.asked-back";

    /// <summary>Staff turned down a request for money that this member was paid.</summary>
    public const string DirectPaymentKept = "billing.direct-payment.kept";

    // ── What happens to an organization's money (1 Jan 2027) ─────────────

    public const string OrganizationWalletReceived = "billing.organization-wallet.received";
    public const string OrganizationWalletAskedBack = "billing.organization-wallet.asked-back";
    public const string OrganizationWalletKept = "billing.organization-wallet.kept";
    public const string OrganizationWalletGivenBack = "billing.organization-wallet.given-back";
    public const string OrganizationWalletTakenBack = "billing.organization-wallet.taken-back";
    public const string OrganizationWalletTakenOut = "billing.organization-wallet.taken-out";
    public const string OrganizationWalletStatus = "billing.organization-wallet.status";

    // ── Money security (BSEC-007, 10 Nov 2026) ───────────────────────────
    //
    // Filed under security, not billing, and that is the point of them. Billing can be muted; these
    // two are the only notices that let a member catch a payout they did not ask for, so they are
    // Critical in a mandatory category and reach somebody who has switched everything else off.

    /// <summary>Somewhere new was added for a member's money to go. Nobody was told before.</summary>
    public const string PayoutDestinationAdded = "security.payout-destination.added";

    /// <summary>
    /// Somebody asked to take money out of a member's wallet. Nobody was told before — the
    /// withdrawal lifecycle raised nothing at the one moment the member could still cancel.
    /// </summary>
    public const string WithdrawalRequested = "security.withdrawal.requested";

    // ── Moderation cases (7 Nov 2026) ────────────────────────────────────
    public const string ModerationCaseHidden = "moderation.case.hidden";
    public const string ModerationCaseHiddenAutomatically = "moderation.case.hidden-automatically";
    public const string ModerationCaseRemoved = "moderation.case.removed";
    public const string ModerationCaseRestored = "moderation.case.restored";
    public const string ModerationReportOutcome = "moderation.report.outcome";
    public const string ModerationCaseStood = "moderation.case.stood";

    // ── Appeals (7 Nov 2026) ─────────────────────────────────────────────
    public const string AppealUpheld = "trust.appeal.upheld";
    public const string VerificationMoreInformation = "trust.verification.more-information";
    public const string AppealRefused = "trust.appeal.refused";

    // ── Verified creators (23 Dec 2026) ──────────────────────────────────
    //
    // The creator programme's own check. The identity check is Trust's, at the top of this file.
    public const string CreatorVerificationApproved = "creator.verification.approved";
    public const string CreatorVerificationRefused = "creator.verification.refused";

    /// <summary>A refusal in a later year, when the one appeal has already been used.</summary>
    public const string CreatorVerificationRefusedWithoutAppeal = "creator.verification.refused-without-appeal";
    public const string CreatorVerificationAppealRefused = "creator.verification.appeal-refused";
    public const string CreatorVerificationMoreInformation = "creator.verification.more-information";

    /// <summary>The same with a date to answer by. A template cannot leave out half a sentence.</summary>
    public const string CreatorVerificationMoreInformationByDate = "creator.verification.more-information-by-date";
    public const string CreatorVerificationSuspended = "creator.verification.suspended";
    public const string CreatorVerificationEnded = "creator.verification.ended";
}
