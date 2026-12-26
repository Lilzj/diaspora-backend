using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// The wording for Community's, Community Life's, Guides', Knowledge's and Providers' messages.
/// <para>
/// <b>None of these name the person who acted.</b> "Somebody replied to you" rather than
/// "Marcus replied to you" — because the published contracts carry an author identifier and not a
/// display name, and resolving one would mean this module querying Identity for a name to put in a
/// push banner. The client resolves the name when the member opens the thread, where it belongs.
/// </para>
/// </summary>
public sealed class CommunityNotificationTemplateContributor : INotificationTemplateContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates()
    {
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.CommunityMention,
            CategoryKey = NotificationCategoryKeys.Community,
            Priority = NotificationPriority.High,
            RouteTemplate = "/content/{contenttype}/{contentid}",
            Description = "Somebody named a member in a post or a comment.",
            Variables =
            [
                new TemplateVariableSeed { Name = "contentid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "contenttype", IsRequired = false, Sample = "Post" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You were mentioned",
                    Body = "Somebody mentioned you in a {contenttype}. Open it to reply.",
                    ShortBody = "You were mentioned in a {contenttype}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.CommunityReply,
            CategoryKey = NotificationCategoryKeys.Community,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/content/{contenttype}/{contentid}",
            Description = "Somebody replied to a member's comment.",
            Variables =
            [
                new TemplateVariableSeed { Name = "contentid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "contenttype", IsRequired = false, Sample = "post" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "New reply",
                    Body = "Somebody replied to your comment.",
                    ShortBody = "Somebody replied to your comment."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.CommunityComment,
            CategoryKey = NotificationCategoryKeys.Community,
            Priority = NotificationPriority.Low,
            RouteTemplate = "/content/{contenttype}/{contentid}",
            Description = "Somebody commented on a member's content.",
            Variables =
            [
                new TemplateVariableSeed { Name = "contentid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "contenttype", IsRequired = false, Sample = "post" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "New comment",
                    Body = "Somebody commented on your post.",
                    PluralBody = "There are new comments on your post.",
                    ShortBody = "New comment on your post."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.CommunityReaction,
            CategoryKey = NotificationCategoryKeys.Community,
            Priority = NotificationPriority.Low,
            RouteTemplate = "/content/{contenttype}/{contentid}",
            Description = "Somebody reacted to a member's content.",
            Variables =
            [
                new TemplateVariableSeed { Name = "contentid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "contenttype", IsRequired = false, Sample = "post" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "New reaction",
                    Body = "Somebody reacted to your post.",
                    PluralBody = "People reacted to your post.",
                    ShortBody = "New reaction on your post."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.CommunityModeration,
            CategoryKey = NotificationCategoryKeys.Moderation,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/community-guidelines",
            Description = "A moderator decided something about a member's content.",

            // The moderator is never named. It is a safety problem for them and a policy problem for
            // the platform, and the decision is the platform's rather than an individual's.
            Variables =
            [
                new TemplateVariableSeed { Name = "action", Sample = "Removed" },
                new TemplateVariableSeed { Name = "contenttype", IsRequired = false, Sample = "Post" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "A moderation decision about your content",
                    Body = "Your {contenttype} was {action} under our community guidelines. Open the guidelines to see why and how to appeal.",
                    ShortBody = "Your {contenttype} was {action}."
                }
            ]
        };

        // The same decision with the reason, in plain words (7 Nov 2026). The one above declared no
        // reason and read "Your post was reject".
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.CommunityModerationWithReason,
            CategoryKey = NotificationCategoryKeys.Moderation,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/profile/community-guidelines",
            Description = "A community's moderators decided something about a member's content, with the reason.",
            Variables =
            [
                new TemplateVariableSeed { Name = "action", Sample = "removed" },
                new TemplateVariableSeed { Name = "contenttype", IsRequired = false, Sample = "post" },
                new TemplateVariableSeed { Name = "reasontext", IsRequired = false, Sample = "The reason given: personal attacks. " }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your {contenttype} was {action}",
                    Body = "Your {contenttype} was {action} by the community's moderators. {reasontext}"
                        + "The community guidelines explain what is allowed, and you can appeal from Profile, Appeals.",
                    ShortBody = "Your {contenttype} was {action}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EventRsvpConfirmed,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/event/{eventid}",
            Description = "A member's response to an event was recorded.",
            Variables =
            [
                new TemplateVariableSeed { Name = "status", Sample = "Going" },
                new TemplateVariableSeed
                {
                    Name = "partysize", Format = TemplateVariable.NumberFormat, Sample = "2"
                },
                new TemplateVariableSeed { Name = "eventid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You are {status}",
                    Body = "Your response has been recorded for {partysize} person.",
                    PluralBody = "Your response has been recorded for {partysize} people.",
                    ShortBody = "You are {status}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EventRsvpForOrganizer,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Low,
            RouteTemplate = "/community-life/event/{eventid}",
            Description = "Tells an organizer somebody responded to their event. B13.1.",
            Variables =
            [
                new TemplateVariableSeed { Name = "status", Sample = "Going" },
                new TemplateVariableSeed
                {
                    Name = "partysize", Format = TemplateVariable.NumberFormat, Sample = "2"
                },
                new TemplateVariableSeed
                {
                    Name = "goingcount", Format = TemplateVariable.NumberFormat, Sample = "48"
                },
                new TemplateVariableSeed { Name = "eventid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",

                    // The count, not the name. Who is coming is the most socially sensitive thing
                    // Community Life holds, and the guest list stays on the organizer's screen
                    // rather than travelling into a push notification.
                    Title = "New response to your event",
                    Body = "Somebody is coming. {goingcount} places are now taken.",
                    ShortBody = "New response to your event."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EventCheckedIn,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Silent,
            RouteTemplate = "/community-life/event/{eventid}",
            Description = "A member arrived at an event. Recorded, never pushed.",
            Variables =
            [
                new TemplateVariableSeed { Name = "eventid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Checked in",
                    Body = "Your arrival has been recorded. Enjoy the event.",
                    ShortBody = "Checked in."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationMembershipApproved,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/org/{organizationid}",
            Description = "An organisation approved a member's request to join.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "role", Sample = "a member" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your request was approved",
                    Body = "{organization} approved your request to join. You are now {role}.",
                    ShortBody = "An organisation approved your request to join."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationMembershipRestored,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/org/{organizationid}",

            // The removal itself is never announced, so this may be the first they hear of it. It
            // says who acted and what they are now, and leaves the reason to the organization.
            Description = "An administrator brought back a member who had been removed.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "role", Sample = "a member" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You are a member again",
                    Body = "An administrator of {organization} brought you back as {role}.",
                    ShortBody = "An administrator brought you back into an organisation."
                }
            ]
        };

        // ── B13.3 ───────────────────────────────────────────────────────────────────────────
        //
        // Four event contracts the platform published and nothing acted on, and one membership
        // outcome. Every one of them is a fact somebody rearranged their week around; before this
        // they discovered it by opening the app.
        //
        // None of them names who did it. The contracts carry a changer's identifier and not a
        // display name, and resolving one would mean this module asking Identity for a name to put
        // on a lock screen.

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EventCancelled,
            CategoryKey = NotificationCategoryKeys.Events,

            // High rather than Critical. Critical overrides quiet hours, and quiet hours exist so a
            // member is not woken at 03:00 — a cancellation they will read at breakfast, in time,
            // does not earn that. A cancellation an hour before the doors would, and the platform
            // cannot tell the two apart from this contract alone.
            Priority = NotificationPriority.High,
            RouteTemplate = "/community-life/event/{eventid}",
            Description = "An event somebody was going to was cancelled.",
            Variables =
            [
                new TemplateVariableSeed { Name = "title", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "eventid", Sample = "8f2c" },
                new TemplateVariableSeed
                {
                    Name = "startsat", Format = TemplateVariable.DateTimeFormat, IsRequired = false
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{title} was cancelled",
                    Body = "The organizer has cancelled this event. Your place has been released.",
                    ShortBody = "{title} was cancelled."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EventRescheduled,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.High,
            RouteTemplate = "/community-life/event/{eventid}",
            Description = "An event somebody was going to moved to a different time.",
            Variables =
            [
                new TemplateVariableSeed { Name = "title", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "eventid", Sample = "8f2c" },

                // Rendered in the reader's own zone by the renderer, from the instant on the
                // contract. Passing the event's local wall-clock string instead would show somebody
                // in London a time in Lagos and give them no way to know it.
                new TemplateVariableSeed
                {
                    Name = "startsat", Format = TemplateVariable.DateTimeFormat
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{title} has moved",
                    Body = "This event now starts at {startsat}. Your place is unchanged.",
                    ShortBody = "{title} now starts at {startsat}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EventUpdated,
            CategoryKey = NotificationCategoryKeys.Events,

            // Normal, and only material changes reach it at all — the consumer drops the rest. A
            // member who is told about a corrected typo stops reading the ones about a new venue.
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/event/{eventid}",
            Description = "Something material about an event changed.",
            Variables =
            [
                new TemplateVariableSeed { Name = "title", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "eventid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{title} has changed",
                    Body = "The organizer has updated the details. Open it to see what changed.",
                    ShortBody = "{title} has changed."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EventReminder,
            CategoryKey = NotificationCategoryKeys.Events,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/event/{eventid}",
            Description = "The day before an event a member said they were coming to.",
            Variables =
            [
                new TemplateVariableSeed { Name = "title", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "eventid", Sample = "8f2c" },

                // "on Sat 16 Mar at 19:00". Not "tomorrow": this is Normal, so quiet hours can hold
                // the push past midnight and a digest can carry it to the morning, and the day it is
                // read is not known when it is written. A date is true whenever it arrives.
                new TemplateVariableSeed
                {
                    Name = "startsat", Format = TemplateVariable.WhenFormat, Sample = "on Sat 16 Mar at 19:00"
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{title}",
                    Body = "This starts {startsat}. You said you were going.",
                    ShortBody = "Starts {startsat}. You said you were going."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationMembershipLapsed,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/org/{organizationid}",

            // Lapsed, not removed. The distinction is the whole message: one is an administrative
            // date passing and is reversible by asking, the other is a decision somebody made about
            // you. Telling a member they were removed when their renewal simply expired is the kind
            // of wording mistake that costs an organization a member.
            Description = "A membership expired because its renewal window passed.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your membership has lapsed",
                    Body = "Your membership expired when its renewal window passed. You can ask to "
                        + "rejoin at any time.",
                    ShortBody = "Your membership has lapsed."
                }
            ]
        };

        // ── Joining and running an organization, 22 Dec 2026 ────────────────────────────────
        //
        // The inbox names the organization and the phone does not. A title and a short body are what a
        // locked phone shows, and that somebody belongs to a mosque, a union or a support group, or
        // asked to, is not for whoever is holding it. Keep it so in anything added here: these rows are
        // written once, and the seeder never updates one.

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationRequestsWaiting,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/org/members/{organizationid}",
            Description = "Somebody asked to join an organisation. For the people who can answer.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" },
                new TemplateVariableSeed
                {
                    Name = "count", Format = TemplateVariable.NumberFormat, Sample = "3"
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Somebody wants to join",
                    Body = "{organization} has a request to answer.",
                    PluralBody = "{organization} has {count} requests to answer.",
                    ShortBody = "An organisation you help to run has a request to answer."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationRequestDeclined,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/org/{organizationid}",
            Description = "An organisation declined a request to join, and shared no reason.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your request was declined",
                    Body = "{organization} declined your request to join. You can ask again.",
                    ShortBody = "An organisation declined your request to join."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationRequestDeclinedWithReason,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/org/{organizationid}",
            Description = "An organisation declined a request to join, and wrote why.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "reason", Sample = "We are full until March" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your request was declined",

                    // In quotation marks, so that nobody takes it for something Diaspora said.
                    Body = "{organization} declined your request to join. They wrote: “{reason}”. "
                        + "You can ask again.",
                    ShortBody = "An organisation declined your request to join."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationInvitationReceived,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,

            // The page itself, which is where an invitation is answered.
            RouteTemplate = "/community-life/org/{organizationid}",
            Description = "An organisation invited somebody to join it.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "role", Sample = "a volunteer" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You are invited to join",
                    Body = "{organization} has invited you to join as {role}. You can accept or decline.",
                    ShortBody = "An organisation has invited you to join."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationRoleRaised,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/community-life/org/{organizationid}",
            Description = "A member was given a bigger role in an organisation.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" },
                new TemplateVariableSeed { Name = "role", Sample = "an administrator" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You have a new role",
                    Body = "{organization} has made you {role}.",
                    ShortBody = "An organisation you belong to has given you a new role."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationOwnershipOffered,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.High,
            RouteTemplate = "/community-life/org/ownership/{organizationid}",
            Description = "The owner of an organisation asked a member to take it over.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" },
                new TemplateVariableSeed
                {
                    Name = "expiresat", Format = TemplateVariable.DateFormat, Sample = "5 Jan 2027"
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You are asked to take over an organisation",
                    Body = "The owner of {organization} has asked you to take it over. You can accept or "
                        + "decline, and the offer runs out on {expiresat}.",
                    ShortBody = "Its owner has asked you. You can accept or decline."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationOwnershipAccepted,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.High,
            RouteTemplate = "/community-life/org/{organizationid}",
            Description = "The member who was asked to take an organisation over accepted.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your organisation has a new owner",
                    Body = "The person you asked to take over {organization} has accepted. You are now one "
                        + "of its administrators.",
                    ShortBody = "The person you asked has accepted."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationOwnershipDeclined,
            CategoryKey = NotificationCategoryKeys.Organizations,
            Priority = NotificationPriority.Normal,

            // Where their reason is, if they gave one, and where somebody else can be asked.
            RouteTemplate = "/community-life/org/ownership/{organizationid}",
            Description = "The member who was asked to take an organisation over declined.",
            Variables =
            [
                new TemplateVariableSeed { Name = "organization", Sample = "Lagos Supper Club" },
                new TemplateVariableSeed { Name = "organizationid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your offer to hand over an organisation was declined",
                    Body = "The person you asked to take over {organization} has declined. You are still "
                        + "its owner, and you can ask somebody else.",
                    ShortBody = "The person you asked has declined."
                }
            ]
        };
    }
}
