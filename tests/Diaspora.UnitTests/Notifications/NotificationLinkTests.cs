using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Conversations.Catalog;
using Diaspora.Modules.Integrations.Catalog;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// Every notice opens a screen the app has (22 Dec 2026).
/// <para>
/// <see cref="DeepLinkRouteTableTests"/> checks the table of prefixes and never looked at the templates, and
/// twenty-one of their links pointed nowhere. Thirteen the table itself refused, so the notice went out with
/// none. The others passed on their first word alone: <c>/community-life/volunteer/hours</c> begins like a
/// real address and names no screen, and a post's identifier in <c>/community/…</c> opened a community that
/// does not exist.
/// </para>
/// <para>
/// These render the templates the catalogue seeds, through the renderer that sends them.
/// </para>
/// </summary>
public sealed class NotificationLinkTests
{
    /// <summary>What every identifier in a link becomes here, so a word that is not one cannot pass for it.</summary>
    private const string Id = "8f2c";

    /// <summary>What every community's name becomes. The app looks a community up by name, never by identifier.</summary>
    private const string Slug = "nigerians-in-leeds";

    /// <summary>
    /// The app's screens that a notice may open: files under <c>src/app</c> in <c>diaspora-app</c>, where a
    /// name in brackets is filled in. A literal, because nothing here can see that repository;
    /// <c>deep-link-contract.test.ts</c> there holds the same list and checks that each file exists. Add a
    /// screen to both.
    /// </summary>
    private static readonly string[] AppScreens =
    [
        "/automation/[id]",
        "/automation/searches",
        "/community/[slug]",
        "/community/[slug]/ownership",
        "/community-life/event/[id]",
        "/community-life/membership/[id]",
        "/community-life/org/[id]",
        "/community-life/org/members/[id]",
        "/community-life/org/ownership/[id]",
        "/community-life/org/wallet/[id]",
        "/community-life/poll/[id]",
        "/community-life/volunteer/[id]",
        "/community-life/volunteer/dashboard",
        "/conversation/[id]",
        "/creator/verification",
        "/guide/[id]",
        "/housing/[id]",
        "/intelligence/notice/[id]",
        "/job/[id]",
        "/job/applications",
        "/job/hiring",
        "/marketplace/[id]",
        "/notifications",
        "/profile",
        "/profile/account-security",
        "/profile/appeals",
        "/profile/community-guidelines",
        "/profile/moderation/[caseId]",
        "/profile/trust-center",
        "/provider/[id]",
        "/settings/integrations",
        "/settings/integrations/calendar",
        "/update/[id]",
        "/verification/country",
        "/wallet",
        "/wallet/payments/[id]",
        "/wallet/payout-accounts",
        "/wallet/placements/[id]",
        "/wallet/receipts/[reference]",
        "/wallet/subscription"
    ];

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly DefaultTemplateRenderer _renderer = new(new DefaultDeepLinkResolver(), new FakeClock(Now));

    // ── Every template ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Every_link_and_button_opens_a_screen_the_app_has()
    {
        var links = Seeds().SelectMany(LinksOf).ToList();

        links.Should().HaveCountGreaterThan(100, "the sweep has to read the links it checks");

        var dead = links
            .Where(link => link.Authored is not null && !OpensAScreen(link.Rendered))
            .Select(link => $"{link.Key}: {link.Authored} → {link.Rendered ?? "no link"}")
            .ToList();

        dead.Should().BeEmpty(
            "tapping one of these opens nothing ({0}):{1}{2}",
            dead.Count,
            Environment.NewLine,
            string.Join(Environment.NewLine, dead));
    }

    [Fact]
    public void A_notice_has_no_link_only_on_purpose() =>
        Seeds().Where(seed => seed.RouteTemplate is null).Select(seed => seed.Key).Should().Equal(
            // The app shows no learning path, and a country's page would send somebody to look for one.
            NotificationTemplateKeys.LearningPathUpdated);

    [Theory]
    [InlineData("/job/applications", true)]
    [InlineData("/provider/" + Id, true)]
    [InlineData("/community/" + Slug + "/ownership", true)]
    [InlineData("/community/" + Id, false)]
    [InlineData("/community-life/volunteer/hours", false)]
    [InlineData("/provider/" + Id + "/reviews", false)]
    [InlineData("/provider/", false)]
    [InlineData("/job", false)]
    [InlineData(null, false)]
    public void The_sweep_knows_a_screen_from_an_address_that_looks_like_one(string? route, bool opens) =>
        OpensAScreen(route).Should().Be(opens);

    // ── Templates already in a database ─────────────────────────────────────────────────────────

    /// <summary>
    /// Every template production held on 22 Dec 2026 whose link opened nothing, with the address stored
    /// there and the screen it means.
    /// </summary>
    public static TheoryData<string, string, string?> Stored() => new()
    {
        { NotificationTemplateKeys.JobApplicationReceived, "/jobs/{jobid}", "/job/applications" },
        { NotificationTemplateKeys.JobApplicationForEmployer, "/jobs/{jobid}/applications", "/job/hiring" },
        { NotificationTemplateKeys.JobShortlisted, "/jobs/{jobid}", "/job/applications" },
        { NotificationTemplateKeys.JobInterviewScheduled, "/jobs/{jobid}", "/job/applications" },
        { NotificationTemplateKeys.JobInterviewReminder, "/jobs/{jobid}", "/job/applications" },
        { NotificationTemplateKeys.JobOfferExtended, "/jobs/{jobid}", "/job/applications" },
        { NotificationTemplateKeys.JobOfferReminder, "/jobs/{jobid}", "/job/applications" },
        { NotificationTemplateKeys.ProviderReviewPublished, "/providers/{providerid}", $"/provider/{Id}" },
        { NotificationTemplateKeys.ProviderRecommendationPublished, "/providers/{providerid}", $"/provider/{Id}" },
        { NotificationTemplateKeys.ProviderReviewReceived, "/providers/{providerid}/reviews", $"/provider/{Id}" },
        { NotificationTemplateKeys.ProviderRecommendationReceived, "/providers/{providerid}", $"/provider/{Id}" },
        { NotificationTemplateKeys.GuideFeatured, "/guides/{guideid}", $"/guide/{Id}" },
        { NotificationTemplateKeys.KnowledgeGuideFeatured, "/knowledge/{countrycode}", $"/guide/{Id}" },
        { NotificationTemplateKeys.LearningPathUpdated, "/learning/{learningpathkey}", null },
        {
            NotificationTemplateKeys.VolunteerApplicationDecided,
            "/community-life/volunteer/applications/{applicationid}",
            "/community-life/volunteer/dashboard"
        },
        {
            NotificationTemplateKeys.VolunteerAssignmentCreated,
            "/community-life/volunteer/assignments/{assignmentid}",
            "/community-life/volunteer/dashboard"
        },
        {
            NotificationTemplateKeys.VolunteerHoursConfirmed,
            "/community-life/volunteer/hours",
            "/community-life/volunteer/dashboard"
        },
        { NotificationTemplateKeys.CommunityMention, "/community/{contentid}", $"/update/{Id}" },
        { NotificationTemplateKeys.CommunityReply, "/community/{contentid}", $"/update/{Id}" },
        { NotificationTemplateKeys.CommunityComment, "/community/{contentid}", $"/update/{Id}" },
        { NotificationTemplateKeys.CommunityReaction, "/community/{contentid}", $"/update/{Id}" }
    };

    /// <summary>
    /// The seeder leaves a template alone once it exists, so correcting the catalogue reaches new databases
    /// only. The link of a stored one has to come right as well, and be the same.
    /// </summary>
    [Theory]
    [MemberData(nameof(Stored))]
    public void A_template_stored_with_its_old_address_opens_the_same_screen(string key, string stored, string? screen)
    {
        var seed = Seed(key);

        Render(seed with { RouteTemplate = stored }).Route.Should().Be(screen, "that is what production holds");
        Render(seed).Route.Should().Be(screen, "that is what a new database holds");
    }

    [Fact]
    public void The_button_on_a_stored_offer_opens_the_same_screen()
    {
        var seed = Seed(NotificationTemplateKeys.JobOfferExtended);
        var button = seed.Actions.Should().ContainSingle().Subject;

        Render(seed with { Actions = [button with { RouteTemplate = "/jobs/{jobid}" }] })
            .Actions.Should().ContainSingle().Which.Route.Should().Be("/job/applications");
        Render(seed).Actions.Should().ContainSingle().Which.Route.Should().Be("/job/applications");
    }

    [Fact]
    public void Every_retired_address_is_checked_above() =>
        DeepLinkRouteTable.RetiredAddresses.Keys.Should().BeSubsetOf(
            Stored().Select(row => (string)row[1]!), "an address nobody checks may open anything");

    /// <summary>The catalogue says where a notice goes now. The list is for what is already stored.</summary>
    [Fact]
    public void No_template_is_written_with_a_retired_address() =>
        Seeds()
            .SelectMany(seed => seed.Actions.Select(action => action.RouteTemplate).Append(seed.RouteTemplate))
            .Should().NotContain(address => address != null
                && DeepLinkRouteTable.RetiredAddresses.ContainsKey(address));

    // ── What was commented on, reacted to or named ──────────────────────────────────────────────

    /// <summary>The kind as the community module publishes it, and the screen that shows one.</summary>
    public static TheoryData<string, string?> Kinds() => new()
    {
        { "post", $"/update/{Id}" },
        { "guide", $"/guide/{Id}" },
        { "listing", $"/provider/{Id}" },
        { "job", $"/job/{Id}" },
        { "housing", $"/housing/{Id}" },
        { "marketplace", $"/marketplace/{Id}" },
        { "event", $"/community-life/event/{Id}" },
        { "organization", $"/community-life/org/{Id}" },
        { "poll", $"/community-life/poll/{Id}" },
        { "notice", $"/intelligence/notice/{Id}" },

        // No screen shows one by its own identifier. No link leaves the member in their inbox, which is
        // better than a page that says it cannot be found.
        { "comment", null },
        { "member", null },
        { "message", null },
        { "other", null }
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_community_notice_opens_what_it_is_about(string kind, string? screen)
    {
        var link = Render(Seed(NotificationTemplateKeys.CommunityReply), kind).Route;

        link.Should().Be(screen);
        (link is null || OpensAScreen(link)).Should().BeTrue();
    }

    [Fact]
    public void Every_kind_of_content_is_decided_above() =>
        Kinds().Select(row => (string)row[0]!).Should().BeEquivalentTo(
            Enum.GetNames<CommunityContentType>().Select(name => name.ToLowerInvariant()),
            "a new kind needs its screen, or a decision that it has none");

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A template's own link and its buttons', as authored and as the member receives them.</summary>
    private IEnumerable<(string Key, string? Authored, string? Rendered)> LinksOf(NotificationTemplateSeed seed)
    {
        var rendered = Render(seed);

        return seed.Actions
            .OrderBy(action => action.Position)
            .ThenBy(action => action.Key, StringComparer.Ordinal)
            .Zip(rendered.Actions, (action, button) => ($"{seed.Key} ({action.Key})", action.RouteTemplate, button.Route))
            .Append((seed.Key, seed.RouteTemplate, rendered.Route));
    }

    /// <summary>Built and published as the seeder does it, so one that could not be published fails here.</summary>
    private RenderedTemplate Render(NotificationTemplateSeed seed, string kind = "post")
    {
        var template = new NotificationTemplateSeedAssembler(NullLogger<NotificationTemplateSeedAssembler>.Instance)
            .Build(seed, new FakeGuidGenerator(), Now);

        template.Should().NotBeNull("{0} has to publish, or nobody is told anything", seed.Key);

        var result = _renderer.Render(new TemplateRenderRequest
        {
            Template = template!,
            Language = "en",
            TimeZoneId = "UTC",
            Values = ValuesFor(seed, kind)
        });

        result.IsSuccess.Should().BeTrue("{0} has to render", seed.Key);

        return result.Value;
    }

    /// <summary>Every value a template declares, each identifier the same recognisable one.</summary>
    private static Dictionary<string, object?> ValuesFor(NotificationTemplateSeed seed, string kind)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        foreach (var variable in seed.Variables)
        {
            values[variable.Name] = variable.Format switch
            {
                TemplateVariable.DateTimeFormat or TemplateVariable.DateFormat or TemplateVariable.WhenFormat
                    or TemplateVariable.TimeFormat => Now,
                TemplateVariable.NumberFormat or TemplateVariable.CurrencyFormat => 5,
                _ => variable.Name.EndsWith("slug", StringComparison.OrdinalIgnoreCase) ? Slug : Id
            };
        }

        // What the consumers supply whether or not the template declares it.
        values["contenttype"] = kind;

        return values;
    }

    private static bool OpensAScreen(string? route) => AppScreens.Select(Filled).Contains(route);

    /// <summary>A screen's address once its brackets are filled in, as they are in <see cref="ValuesFor"/>.</summary>
    private static string Filled(string screen) =>
        string.Join('/', screen.Split('/').Select(segment => segment switch
        {
            "[slug]" => Slug,
            _ when segment.StartsWith('[') => Id,
            _ => segment
        }));

    private static NotificationTemplateSeed Seed(string key) => Seeds().Single(seed => seed.Key == key);

    /// <summary>Every template of every contributor, in the four modules that have one.</summary>
    private static IEnumerable<NotificationTemplateSeed> Seeds()
    {
        var contributors = new[]
            {
                typeof(CommerceNotificationTemplateContributor),
                typeof(AutomationNotificationTemplateContributor),
                typeof(ConversationNotificationTemplateContributor),
                typeof(IntegrationNotificationTemplateContributor)
            }
            .SelectMany(anchor => anchor.Assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                && typeof(INotificationTemplateContributor).IsAssignableFrom(type))
            .Select(type => (INotificationTemplateContributor)Activator.CreateInstance(type)!)
            .ToList();

        contributors.Should().HaveCountGreaterThan(12, "every module that writes a notice is read");

        return contributors.SelectMany(contributor => contributor.GetTemplates());
    }
}
