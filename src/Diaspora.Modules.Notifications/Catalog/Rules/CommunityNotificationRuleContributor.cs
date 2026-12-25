using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Extensibility.Routing;

namespace Diaspora.Modules.Notifications.Catalog.Rules;

/// <summary>
/// How Community's and Community Life's published facts become messages.
/// <para>
/// <b>This file is where the brief's digest examples actually live.</b> Reactions are Low and
/// digest-bound; mentions are High and immediate; a moderation decision is High, in a mandatory
/// category, and cannot be silenced at all. The difference between somebody enjoying the platform
/// and switching notifications off entirely is almost entirely in these four rows.
/// </para>
/// </summary>
public sealed class CommunityNotificationRuleContributor : INotificationRuleContributor
{
    private static readonly NotificationChannelKind[] InAppAndPush =
        [NotificationChannelKind.InApp, NotificationChannelKind.Push];

    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationRuleSeed> GetRules()
    {
        yield return new NotificationRuleSeed
        {
            Key = "community.mention",
            EventName = typeof(CommunityMentionCreatedIntegrationEvent).FullName!,
            Audience = "mentioned",
            TemplateKey = NotificationTemplateKeys.CommunityMention,
            CategoryKey = NotificationCategoryKeys.Community,

            // The one community signal that is genuinely urgent: a mention is somebody asking you a
            // question in public.
            Priority = NotificationPriority.High,
            Channels = InAppAndPush
        };

        yield return new NotificationRuleSeed
        {
            Key = "community.reply",
            EventName = typeof(CommunityCommentAddedIntegrationEvent).FullName!,
            Audience = "comment-parent-author",
            TemplateKey = NotificationTemplateKeys.CommunityReply,
            CategoryKey = NotificationCategoryKeys.Community,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush,
            DeduplicationWindow = TimeSpan.FromMinutes(10)
        };

        yield return new NotificationRuleSeed
        {
            Key = "community.comment",
            EventName = typeof(CommunityCommentAddedIntegrationEvent).FullName!,
            Audience = "comment-content-author",
            TemplateKey = NotificationTemplateKeys.CommunityComment,
            CategoryKey = NotificationCategoryKeys.Community,
            Priority = NotificationPriority.Low,
            Policy = DeliveryPolicy.Digest,
            Channels = [NotificationChannelKind.InApp]
        };

        yield return new NotificationRuleSeed
        {
            Key = "community.reaction",
            EventName = typeof(CommunityReactionAddedIntegrationEvent).FullName!,
            Audience = "content-author",
            TemplateKey = NotificationTemplateKeys.CommunityReaction,
            CategoryKey = NotificationCategoryKeys.Community,
            Priority = NotificationPriority.Low,
            Policy = DeliveryPolicy.Digest,
            Channels = [NotificationChannelKind.InApp],

            // No effect: the consumer groups reactions on the post, and a window is not applied to a
            // message with a group key. Twelve people reacting to one post is twelve entries.
            DeduplicationWindow = TimeSpan.FromHours(1)
        };

        yield return new NotificationRuleSeed
        {
            Key = "moderation.decision",
            EventName = typeof(CommunityModerationDecidedIntegrationEvent).FullName!,
            Audience = "content-author",
            TemplateKey = NotificationTemplateKeys.CommunityModerationWithReason,
            CategoryKey = NotificationCategoryKeys.Moderation,
            // Critical, and by email too (7 Nov 2026): somebody's content was taken down, and the
            // owner's rule is that they are told every time, wherever they are.
            Priority = NotificationPriority.Critical,
            Channels = [NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email],

            // No window: a post put back and taken down again within the hour was taken down twice.
            DeduplicationWindow = TimeSpan.Zero
        };

        yield return new NotificationRuleSeed
        {
            Key = "events.rsvp.confirmed",
            EventName = typeof(RsvpSubmittedIntegrationEvent).FullName!,
            Audience = "attendee",
            TemplateKey = NotificationTemplateKeys.EventRsvpConfirmed,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Normal,
            Channels = [NotificationChannelKind.InApp],

            // No window: somebody on the waiting list can be given a place minutes after they joined it, and
            // only this says so. An answer that stays the same is not published.
            DeduplicationWindow = TimeSpan.Zero
        };

        // B13.1. The organizer side of the same response, addressable for the first time. Digested
        // and de-duplicated by the hour on purpose: an event that fills in an afternoon produces
        // one fact per place taken, and an organizer interrupted three hundred times has been
        // punished for running something popular.
        yield return new NotificationRuleSeed
        {
            Key = "events.rsvp.received",
            EventName = typeof(RsvpSubmittedIntegrationEvent).FullName!,
            Audience = "organizer",
            TemplateKey = NotificationTemplateKeys.EventRsvpForOrganizer,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Low,
            Policy = DeliveryPolicy.Digest,
            Channels = [NotificationChannelKind.InApp],
            DeduplicationWindow = TimeSpan.FromHours(1)
        };

        yield return new NotificationRuleSeed
        {
            Key = "events.checkin.recorded",
            EventName = typeof(EventCheckInCompletedIntegrationEvent).FullName!,
            Audience = "attendee",
            TemplateKey = NotificationTemplateKeys.EventCheckedIn,
            CategoryKey = NotificationCategoryKeys.Events,

            // Silent: a receipt that interrupts somebody standing in the room it refers to is the
            // clearest possible example of a notification nobody asked for. It is still recorded.
            Priority = NotificationPriority.Silent,
            Channels = [NotificationChannelKind.InApp]
        };

        yield return new NotificationRuleSeed
        {
            Key = "organizations.membership.approved",
            EventName = typeof(OrganizationMemberJoinedIntegrationEvent).FullName!,
            Audience = "member",
            TemplateKey = NotificationTemplateKeys.OrganizationMembershipApproved,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };

        // The inbox, never the phone. Nobody is told that they were removed, so this may be how they
        // find out, and a push would show it on a locked screen. See OrganizationMemberLeftConsumer.
        yield return new NotificationRuleSeed
        {
            Key = "organizations.membership.restored",
            EventName = typeof(OrganizationMemberJoinedIntegrationEvent).FullName!,
            Audience = "restored-member",
            TemplateKey = NotificationTemplateKeys.OrganizationMembershipRestored,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = [NotificationChannelKind.InApp]
        };

        // ── B13.3 ───────────────────────────────────────────────────────────────────────────

        yield return new NotificationRuleSeed
        {
            Key = "events.cancelled",
            EventName = typeof(EventCancelledIntegrationEvent).FullName!,
            Audience = "attendee",
            TemplateKey = NotificationTemplateKeys.EventCancelled,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.High,
            Channels = InAppAndPush,

            // No de-duplication window. An event is cancelled once, and the consumer resolves the
            // attendee list per delivery — a second delivery of the same outbox row produces the
            // same recipients, and the dispatcher knows it for the same fact.
            // Setting a window here as well would silence a genuine re-cancellation of a restored
            // event, which is rare and is exactly when somebody most needs telling. Zero, not null: null
            // means the platform's hour.
            DeduplicationWindow = TimeSpan.Zero
        };

        yield return new NotificationRuleSeed
        {
            Key = "events.rescheduled",
            EventName = typeof(EventOccurrenceRescheduledIntegrationEvent).FullName!,
            Audience = "attendee",
            TemplateKey = NotificationTemplateKeys.EventRescheduled,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.High,
            Channels = InAppAndPush,

            // No window: whoever hears only the first of two moves turns up at the wrong time.
            DeduplicationWindow = TimeSpan.Zero
        };

        yield return new NotificationRuleSeed
        {
            Key = "events.updated",
            EventName = typeof(EventUpdatedIntegrationEvent).FullName!,
            Audience = "attendee",
            TemplateKey = NotificationTemplateKeys.EventUpdated,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush,

            // An organizer correcting three things in a row is one message. The consumer already
            // drops immaterial changes; this stops the material ones arriving as a stream.
            DeduplicationWindow = TimeSpan.FromHours(1)
        };

        // The scheduled one, and the only rule in this file that does not send when it matches.
        //
        // The offset is applied to the moment the event names — EventStartsAt, which the RSVP
        // contract carries since B13.3 — exactly as jobs.interview.reminder and
        // housing.viewing.reminder have worked since B13. A response made after the offset has
        // already passed sends immediately rather than being skipped: somebody who says they are
        // coming at nine in the evening for a nine-in-the-morning event still deserves reminding.
        yield return new NotificationRuleSeed
        {
            Key = "events.reminder",
            EventName = typeof(RsvpSubmittedIntegrationEvent).FullName!,

            // Its own audience rather than a second rule on "attendee". The consumer yields this
            // trigger only when the contract carries a start and a title, so a response published
            // before the B13.3 enrichment produces a confirmation and no reminder — rather than a
            // reminder that fires immediately against a missing moment.
            Audience = "attendee-reminder",
            TemplateKey = NotificationTemplateKeys.EventReminder,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Normal,
            Policy = DeliveryPolicy.Scheduled,
            Offset = TimeSpan.FromHours(-24),
            Channels = InAppAndPush
        };

        yield return new NotificationRuleSeed
        {
            Key = "organizations.membership.lapsed",
            EventName = typeof(OrganizationMemberLeftIntegrationEvent).FullName!,
            Audience = "lapsed-member",
            TemplateKey = NotificationTemplateKeys.OrganizationMembershipLapsed,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };

        // ── Joining and running an organization, 22 Dec 2026 ────────────────────────────────

        // Two rules for one request, by whether it is the first to wait (owner, 22 Dec 2026). They share a
        // template, so the second counts its day from whichever of them was last sent.
        yield return new NotificationRuleSeed
        {
            Key = "organizations.requests.first",
            EventName = typeof(OrganizationRequestWaitingIntegrationEvent).FullName!,
            Audience = "first-request",
            TemplateKey = NotificationTemplateKeys.OrganizationRequestsWaiting,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush,

            // Never dropped as a repeat. Whoever was waiting before has been answered, and if this one
            // were lost nobody would know that somebody is waiting again. Somebody who takes a request back
            // and asks again the same day comes under the rule below: nobody has answered them.
            DeduplicationWindow = TimeSpan.Zero
        };

        yield return new NotificationRuleSeed
        {
            Key = "organizations.requests.waiting",
            EventName = typeof(OrganizationRequestWaitingIntegrationEvent).FullName!,
            Audience = "requests-waiting",
            TemplateKey = NotificationTemplateKeys.OrganizationRequestsWaiting,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush,
            DeduplicationWindow = TimeSpan.FromDays(1)
        };

        // In the inbox and never on the phone, where a refusal could be read over somebody's shoulder
        // (owner, 22 Dec 2026). No window on either: asking again and being declined again is news.
        yield return new NotificationRuleSeed
        {
            Key = "organizations.request.declined",
            EventName = typeof(OrganizationRequestDeclinedIntegrationEvent).FullName!,
            Audience = "applicant",
            TemplateKey = NotificationTemplateKeys.OrganizationRequestDeclined,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = [NotificationChannelKind.InApp],
            DeduplicationWindow = TimeSpan.Zero
        };

        yield return new NotificationRuleSeed
        {
            Key = "organizations.request.declined.reason",
            EventName = typeof(OrganizationRequestDeclinedIntegrationEvent).FullName!,
            Audience = "applicant-given-reason",
            TemplateKey = NotificationTemplateKeys.OrganizationRequestDeclinedWithReason,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = [NotificationChannelKind.InApp],
            DeduplicationWindow = TimeSpan.Zero
        };

        yield return new NotificationRuleSeed
        {
            Key = "organizations.invitation.received",
            EventName = typeof(OrganizationInvitationSentIntegrationEvent).FullName!,
            Audience = "invited",
            TemplateKey = NotificationTemplateKeys.OrganizationInvitationReceived,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,

            // In the inbox, and meant to stay there. Inviting is to be by a private link, which the
            // administrator sends themselves (owner, 22 Dec 2026). Opening it makes the invitation, so
            // they are looking at it when this arrives. This is their way back to it.
            Channels = [NotificationChannelKind.InApp],

            // Somebody who says no and is invited again is told once a week, not each time.
            DeduplicationWindow = TimeSpan.FromDays(7)
        };

        // No window: a moderator made an administrator a minute later has two things to be told.
        yield return new NotificationRuleSeed
        {
            Key = "organizations.role.raised",
            EventName = typeof(OrganizationRoleRaisedIntegrationEvent).FullName!,
            Audience = "promoted",
            TemplateKey = NotificationTemplateKeys.OrganizationRoleRaised,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush,
            DeduplicationWindow = TimeSpan.Zero
        };

        // Asked first (owner, 22 Dec 2026). By email as well, whatever they chose for the rest: see
        // AccountMail.
        yield return new NotificationRuleSeed
        {
            Key = "organizations.ownership.offered",
            EventName = typeof(OrganizationOwnershipOfferedIntegrationEvent).FullName!,
            Audience = "successor",
            TemplateKey = NotificationTemplateKeys.OrganizationOwnershipOffered,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.High,
            Channels =
            [
                NotificationChannelKind.InApp,
                NotificationChannelKind.Push,
                NotificationChannelKind.Email
            ],

            // An owner can take an offer back and make it again as often as they like. The first message
            // leads to whichever stands.
            DeduplicationWindow = TimeSpan.FromDays(1)
        };

        // The two answers go out as a community's do. No window on either: each ends an offer, and an
        // owner may hear two on one day.
        yield return new NotificationRuleSeed
        {
            Key = "organizations.ownership.accepted",
            EventName = typeof(OrganizationOwnershipAnsweredIntegrationEvent).FullName!,
            Audience = "ownership-accepted",
            TemplateKey = NotificationTemplateKeys.OrganizationOwnershipAccepted,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.High,
            Channels = [NotificationChannelKind.InApp, NotificationChannelKind.Email],
            DeduplicationWindow = TimeSpan.Zero
        };

        yield return new NotificationRuleSeed
        {
            Key = "organizations.ownership.declined",
            EventName = typeof(OrganizationOwnershipAnsweredIntegrationEvent).FullName!,
            Audience = "ownership-declined",
            TemplateKey = NotificationTemplateKeys.OrganizationOwnershipDeclined,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            Channels = [NotificationChannelKind.InApp],
            DeduplicationWindow = TimeSpan.Zero
        };
    }
}
