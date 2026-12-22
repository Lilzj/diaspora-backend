namespace Diaspora.Modules.Notifications.Infrastructure.DeepLinks;

/// <summary>
/// The client routes this platform knows how to open.
/// <para>
/// <b>Taken from the mobile client's own router, and that is the only reason it can be trusted.</b>
/// Every prefix here corresponds to a screen that exists in the React Native app today. A route that
/// is not on this list either has not shipped yet or is a mistake, and both should cost the link
/// rather than send a member to a blank screen.
/// </para>
/// <para>
/// Prefixes rather than exact routes, because the identifiers are substituted at render time —
/// <c>/job/</c> matches <c>/job/8f2c…</c>. The bare forms are listed separately so a link to a list
/// screen is as valid as one to a record.
/// </para>
/// <para>
/// <b>Remediation Wave G — ten of these were wrong, and the drift was invisible.</b> This table had
/// said <c>/jobs</c>, <c>/guides</c>, <c>/providers</c>, <c>/events</c>, <c>/organizations</c> and
/// <c>/trust</c>; the client's router serves <c>/job/[id]</c>, <c>/guide/[id]</c>,
/// <c>/provider/[id]</c>, <c>/community-life/event/[id]</c>, <c>/community-life/org/[id]</c> and
/// <c>/profile/trust-center</c>. It also omitted <c>/messages</c>, <c>/knowledge</c> and
/// <c>/search</c>, which the client has always had.
/// </para>
/// <para>
/// The consequence was silent on both sides. This resolver refused nothing — the routes passed its
/// own check — and the client's <c>isResolvableRoute</c> then refused them on arrival and fell back
/// to the inbox, which is correct degradation and therefore looks like nothing being wrong. Roughly
/// half of every notification template on the platform deep-linked to a prefix the client would not
/// open, including the highest-volume ones: <c>jobs.application.new</c>,
/// <c>jobs.interview.scheduled</c>, <c>events.reminder</c> and <c>provider.review.received</c>.
/// </para>
/// <para>
/// The plural forms were corrected here rather than in the client because the platform was already
/// internally inconsistent about them: <c>DefaultFeedSectionContributor</c> has always emitted
/// <c>/job</c>, <c>/provider</c> and <c>/community-life/org</c> for its "see all" links. The client's
/// forms are the ones backed by real screens, so they win.
/// </para>
/// <para>
/// A constant rather than configuration: this is the contract between two repositories, and a
/// deployment silently changing it would break the links rather than fix them. A client whose routes
/// genuinely differ registers its own <c>IDeepLinkResolver</c>.
/// </para>
/// <para>
/// <b>This list is asserted against the client's own by a test in each repository.</b> See
/// <c>DeepLinkRouteTableTests</c> here and <c>deep-link-contract.test.ts</c> there. Neither
/// test can see the other repository, so each pins the same literal set — which is what makes a
/// one-sided edit fail rather than drift.
/// </para>
/// <para>
/// <b>A known prefix is not a screen</b> (22 Dec 2026). <c>/community-life/volunteer/hours</c> passed here
/// and in the client and opened nothing, so <c>NotificationLinkTests</c> holds the whole address of every
/// template to the screens the client has.
/// </para>
/// </summary>
public static class DeepLinkRouteTable
{
    /// <summary>Route prefixes the mobile client can open. Ordinal comparison throughout.</summary>
    public static readonly IReadOnlyList<string> KnownPrefixes =
    [
        // Shell and account
        "/notifications",
        "/settings",
        "/profile",
        "/verification",
        "/saved",
        "/search",
        "/explore",

        // Discovery domains. Singular where the client's route is singular — these
        // are `[id]` routes, not collections.
        "/job",
        "/employer",
        "/marketplace",
        "/housing",
        "/provider",
        "/guide",
        "/knowledge",
        "/neighborhood",
        "/country",
        // Official notices, embassies and visa advisories (Phase 10). Added 8 Oct 2026 so a
        // notice notification opens the notice rather than falling back to the inbox.
        "/intelligence",
        "/update",
        "/contributor",

        // Community. `/community` is Phase 13's diaspora communities;
        // `/community-life` is Phase 12's organizations and events. Two different
        // domains sharing a word, and both have their own tree.
        "/community",
        "/community-life",

        // Messaging. `/messages` is the tab, `/conversation` a single thread.
        "/messages",
        "/conversation",

        // Money and creator surfaces.
        "/wallet",
        "/monetization",
        "/creator",

        // Automation and moderation.
        "/automation",
        "/moderation"
    ];

    /// <summary>
    /// The first segment of an address that names a kind of content rather than a screen, as in
    /// <c>/content/{contenttype}/{contentid}</c>. It is never sent: the resolver replaces it with the
    /// screen from <see cref="ContentScreens"/>, which is why it is not a known prefix.
    /// </summary>
    public const string ContentAddress = "/content/";

    /// <summary>
    /// The screen for each kind of content, by the name the community module publishes.
    /// <para>
    /// A comment, a reaction and a mention are about a post, a guide, an official notice or anything else
    /// that can be written on, and the app gives each its own screen. One template serves them all.
    /// </para>
    /// <para>
    /// A kind that is not here opens nothing. A comment is one: no screen shows it by its own identifier,
    /// and the event does not say what it was written on.
    /// </para>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ContentScreens =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["post"] = "/update",
            ["guide"] = "/guide",
            ["listing"] = "/provider",
            ["job"] = "/job",
            ["housing"] = "/housing",
            ["marketplace"] = "/marketplace",
            ["event"] = "/community-life/event",
            ["organization"] = "/community-life/org",
            ["poll"] = "/community-life/poll",
            ["notice"] = "/intelligence/notice"
        };

    /// <summary>
    /// Addresses that templates were once written with, and the one each means now.
    /// <para>
    /// <b>Correcting a template in the catalogue does not correct the one in a database.</b> The seeder
    /// leaves a template alone once it exists, so <c>/guides/{guideid}</c>, put right in the code on
    /// 20 Oct 2026, was still what production held two months later. The resolver reads the stored address
    /// through this list, so a link comes right on the next deployment, no message changes its key and
    /// nobody's edited wording is lost. <b>When a template's address changes, add the old one here.</b>
    /// </para>
    /// <para>
    /// The whole address is the key, because what it meant depends on who was sent it: every
    /// <c>/jobs/{jobid}</c> told a candidate about their own application.
    /// </para>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> RetiredAddresses =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["/jobs/{jobid}"] = "/job/applications",
            ["/jobs/{jobid}/applications"] = "/job/hiring",
            ["/providers/{providerid}"] = "/provider/{providerid}",
            ["/providers/{providerid}/reviews"] = "/provider/{providerid}",
            ["/guides/{guideid}"] = "/guide/{guideid}",
            ["/knowledge/{countrycode}"] = "/guide/{guideid}",
            ["/community/{contentid}"] = "/content/{contenttype}/{contentid}",
            ["/community-life/volunteer/applications/{applicationid}"] = "/community-life/volunteer/dashboard",
            ["/community-life/volunteer/assignments/{assignmentid}"] = "/community-life/volunteer/dashboard",
            ["/community-life/volunteer/hours"] = "/community-life/volunteer/dashboard"
        };
}
