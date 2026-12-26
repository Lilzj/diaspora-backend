using System.Globalization;
using Diaspora.Contracts.Bookmarks.V1.Savers;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.Modules.Automation.Application.Engine;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Automation.Application.Consumers;

// ════════════════════════════════════════════════════════════════════════════════════════════════
// FRONTEND-PHASE18-GAP-009 · GAP-010 · GAP-011 · GAP-012 · GAP-015 · GAP-020 — publications.
//
// Five publishing modules, one matcher. §30 asks for one implementation shared by jobs, marketplace,
// housing, providers and events, and the way that stays true is that each consumer's whole job is to
// reduce its own contract to a flat bag of the filters that module's own list route already accepts.
// Nothing here knows what a saved search is.
//
// A filter whose field is missing matches nothing, so a consumer hands over everything its contract
// says. The one for homes left out where the home is until 24 Dec 2026, and no search with a place in
// it found one.
//
// **A saved search must never surface an item the member could not have found by searching**, and
// the contract says so rather than this file deciding. Something can be published and still not be found:
// it is unlisted, or it is held until staff have looked at it. The publishing module decides which it is
// and sends the answer as `IsListedPublicly` — events since 21 Oct 2026, homes, listings, jobs and guides
// since 23 Dec 2026. The consumers below read that flag and keep no rule of their own: a check in this
// file would be a second, divergent copy of five modules' visibility rules.
//
// When it can be found later, its module publishes it again and says it is not the first time. The matcher
// tells a saved search about one item once, so an item that was held is sent then, and one that was already
// sent is not sent twice.
// ════════════════════════════════════════════════════════════════════════════════════════════════

/// <summary>
/// A job was published.
/// <para>
/// <b>Two things follow from one publication, and one consumer does both</b> — a saved search may
/// match it now, and its closing date is a moment the platform must come back to before. Wave 12 adds
/// the second here rather than in a consumer of its own because
/// <c>No_module_consumes_one_integration_event_twice</c> forbids the second: two settlement owners
/// inside one module for one at-least-once fact is two things happening twice on a redelivery.
/// </para>
/// </summary>
public sealed class JobPublishedAutomationConsumer
    : SavedSearchConsumer<JobPublishedIntegrationEvent>
{
    private readonly AutomationSubjectHorizonService _horizons;
    private readonly IAutomationReminderRepository _reminders;
    private readonly IClock _clock;

    public JobPublishedAutomationConsumer(
        SavedSearchTriggers triggers,
        AutomationEngine engine,
        AutomationSubjectHorizonService horizons,
        IAutomationReminderRepository reminders,
        IClock clock)
        : base(triggers, engine)
    {
        _horizons = horizons;
        _reminders = reminders;
        _clock = clock;
    }

    protected override SavedSearchSubject Subject => SavedSearchSubject.Jobs;

    /// <summary>
    /// FRONTEND-PHASE18-GAP-010 · W12-GAP-002 — <c>job.closingSoon</c>.
    /// <para>
    /// <b>The owner set is empty, and that is the platform's established reading rather than an
    /// omission.</b> The frontend calls this "a job I saved is about to close", and the honest backend
    /// answer to "which jobs did this member save" lives in the Bookmarks module. Everybody may find
    /// the job, so the fact may concern anybody watching for it, and the member's own conditions —
    /// <c>country</c> and <c>category</c>, which are exactly the two the frontend offers on this
    /// trigger — narrow it.
    /// </para>
    /// <para>
    /// 21 Oct 2026: <c>event.created</c> and <c>guide.savedChanged</c> no longer pass an empty set —
    /// the first asks the event's audience, the second asks Bookmarks for the guide's savers through
    /// <c>ISaverDirectory</c>. The same seam could narrow this horizon to a job's savers; it was not
    /// part of that change.
    /// </para>
    /// </summary>
    protected override async Task HandleAsync(
        JobPublishedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        await base.HandleAsync(integrationEvent, cancellationToken);

        if (integrationEvent.ClosingAt is not { } closingAt)
        {
            // "Null means open until the employer closes it." There is no horizon to remember.
            await _reminders.CancelPendingAsync(integrationEvent.JobId, cancellationToken);
            return;
        }

        IReadOnlyList<Guid> audience = [];

        if (integrationEvent.IsListedPublicly is false)
        {
            // The empty owner set of the horizon is everybody. It is armed when the job opens to them.
            audience = Owners(integrationEvent.EmployerId, integrationEvent.EmployerUserId);
        }
        else
        {
            await _horizons.ArmJobClosingAsync(
                integrationEvent.JobId,
                integrationEvent.Title,
                closingAt,
                integrationEvent.CountryCode,
                integrationEvent.CategoryKey,
                cancellationToken);
        }

        // Members can have asked for a reminder before the posting was hidden or closed, and it may have been
        // moved since.
        await _reminders.BringBackAsync(
            integrationEvent.JobId, closingAt, null, audience, _clock.UtcNow, cancellationToken);
    }

    protected override SavedSearchCandidate? ToCandidate(JobPublishedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // It need not be the first time it is published. That one may have been for people with the link, and
        // nobody hears of the same job twice.
        if (integrationEvent.IsListedPublicly is false)
        {
            return null;
        }

        var fields = Fields();
        fields["country"] = integrationEvent.CountryCode;
        fields["category"] = integrationEvent.CategoryKey;
        fields["city"] = integrationEvent.CityName;
        fields["region"] = integrationEvent.RegionName;
        fields["neighbourhood"] = AreaNames.List(null, integrationEvent.CityName, integrationEvent.RegionName);
        fields["workplaceType"] = integrationEvent.WorkplaceType;
        fields["jobType"] = integrationEvent.JobType;
        fields["experienceLevel"] = integrationEvent.ExperienceLevel;
        fields["visaSponsorship"] = integrationEvent.OffersVisaSponsorship ? "true" : "false";

        // Only where the employer disclosed it. A salary bound that matched on an undisclosed figure
        // would be the platform inferring a number the employer chose not to publish.
        if (integrationEvent.IsSalaryDisclosed && integrationEvent.SalaryMinimum is { } minimum)
        {
            fields["salary"] = minimum.ToString(CultureInfo.InvariantCulture);
        }

        // Remediation Wave G. Two faults on one line: the prefix was `/jobs`, which is
        // the API's and not the client's, and the identifier was the slug while the
        // client's route is `/job/[id]`. Correcting only the prefix would have produced
        // a link that resolved to a screen and then queried `GET /api/v1/jobs/{slug}`,
        // which is a different route from `GET /api/v1/jobs/slug/{slug}` and 404s.
        return new SavedSearchCandidate(
            integrationEvent.JobId,
            integrationEvent.Title,
            fields,
            $"/job/{integrationEvent.JobId}");
    }
}

/// <summary>
/// An application was submitted.
/// <para>
/// One consumer, two trigger keys. <c>applicationSubmitted</c> and <c>applicationThreshold</c> are two
/// rules over one fact, and two consumers over one contract would be two settlement owners inside one
/// module — which is what DSP1003 reports and what makes an at-least-once consequence apply twice.
/// </para>
/// </summary>
public sealed class ApplicationSubmittedAutomationConsumer
    : AutomationEventConsumer<ApplicationSubmittedIntegrationEvent>
{
    public ApplicationSubmittedAutomationConsumer(AutomationEngine engine) : base(engine) { }

    protected override IEnumerable<AutomationTriggerContext> Translate(
        ApplicationSubmittedIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["country"] = integrationEvent.CountryCode;
        values["category"] = integrationEvent.CategoryKey;

        // The employer is the owner. The applicant's identity is deliberately not carried: an
        // employer's automation is about their posting, not about who applied to it.
        var owners = Owners(integrationEvent.EmployerId, integrationEvent.EmployerUserId);

        yield return Context(
            "job.applicationSubmitted",
            integrationEvent.EventId,
            owners,
            "Somebody applied to one of your postings.",
            integrationEvent.OccurredAt,
            "job",
            integrationEvent.JobId,
            null,
            null,
            null,
            values);

        yield return Context(
            "job.applicationThreshold",
            integrationEvent.EventId,
            owners,
            "One of your postings reached a number of applications.",
            integrationEvent.OccurredAt,
            "job",
            integrationEvent.JobId,
            null,
            null,
            null,
            values);
    }
}

/// <summary>An application's status moved. Concerns the candidate.</summary>
public sealed class ApplicationStatusChangedAutomationConsumer
    : AutomationEventConsumer<ApplicationStatusChangedIntegrationEvent>
{
    public ApplicationStatusChangedAutomationConsumer(AutomationEngine engine) : base(engine) { }

    protected override IEnumerable<AutomationTriggerContext> Translate(
        ApplicationStatusChangedIntegrationEvent integrationEvent)
    {
        if (integrationEvent.CandidateUserId is not { } candidate)
        {
            // No member the platform can identify. An ordinary outcome; nothing runs.
            yield break;
        }

        var values = Values();

        // Server-evaluated, and this is why: the client's copy of an application status can be stale,
        // and a rule firing on a stale copy is a member told they were shortlisted when they were not.
        values["applicationStatus"] = integrationEvent.CurrentStatus;

        yield return Context(
            "job.applicationStatusChanged",
            integrationEvent.EventId,
            Owners(candidate),

            // The status is a public fact about the member's own application, so the summary may name
            // it. A sensitive *condition's* comparison is what never appears — see the run record.
            $"Your application moved to {integrationEvent.CurrentStatus}.",
            integrationEvent.OccurredAt,
            "application",
            integrationEvent.ApplicationId,
            null,
            null,
            null,
            values);
    }
}

/// <summary>
/// A marketplace listing was published.
/// <para>
/// Saved-search matching, and — Wave 12 — the expiry horizon. One consumer for the same reason the
/// job publication has one: a second over the same contract is a second settlement owner.
/// </para>
/// </summary>
public sealed class ListingPublishedAutomationConsumer
    : SavedSearchConsumer<ListingPublishedIntegrationEvent>
{
    private readonly AutomationSubjectHorizonService _horizons;
    private readonly IAutomationReminderRepository _reminders;
    private readonly IClock _clock;

    public ListingPublishedAutomationConsumer(
        SavedSearchTriggers triggers,
        AutomationEngine engine,
        AutomationSubjectHorizonService horizons,
        IAutomationReminderRepository reminders,
        IClock clock)
        : base(triggers, engine)
    {
        _horizons = horizons;
        _reminders = reminders;
        _clock = clock;
    }

    protected override SavedSearchSubject Subject => SavedSearchSubject.Marketplace;

    /// <summary>
    /// FRONTEND-PHASE18-GAP-011 · W12-GAP-003 — <c>listing.expiring</c>.
    /// <para>
    /// Unlike the job case the owner <i>is</i> specific — the frontend says "one of <b>my</b>
    /// listings" and scopes the trigger to <c>seller</c> — so both the seller profile and the member
    /// behind it are named. <c>SellerUserId</c> is Wave 12's one appended field on this contract, and
    /// it exists for this: a seller-scoped automation's owner is the <em>member</em>, so a horizon
    /// naming only the profile would match nobody.
    /// </para>
    /// <para>
    /// <b>A listing that is renewed or put back on offer is published again</b>, and that is the only message with
    /// its new date. What was cancelled when it was filed away is set again, and members' own reminders move with
    /// it (24 Dec 2026).
    /// </para>
    /// </summary>
    protected override async Task HandleAsync(
        ListingPublishedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        await base.HandleAsync(integrationEvent, cancellationToken);

        if (integrationEvent.ExpiresAt is not { } expiresAt)
        {
            return;
        }

        var horizonValues = Values();
        horizonValues["category"] = integrationEvent.CategoryKey;
        horizonValues["country"] = integrationEvent.CountryCode;
        horizonValues["listingStatus"] = "active";

        var seller = Owners(integrationEvent.SellerId, integrationEvent.SellerUserId);

        await _horizons.ArmAsync(
            "listing.expiring",
            AutomationSubjectKinds.Listing,
            integrationEvent.ListingId,
            integrationEvent.Title,
            expiresAt,
            null,
            seller,
            horizonValues,
            $"{integrationEvent.Title} is about to stop being shown.",
            bringBack: true,
            cancellationToken);

        await _reminders.BringBackAsync(
            integrationEvent.ListingId,
            expiresAt,
            null,
            integrationEvent.IsListedPublicly is false ? seller : [],
            _clock.UtcNow,
            cancellationToken);
    }

    protected override SavedSearchCandidate? ToCandidate(
        ListingPublishedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // A listing can be held as it is published. It is announced again once staff clear it.
        if (integrationEvent.IsListedPublicly is false)
        {
            return null;
        }

        var fields = Fields();
        fields["country"] = integrationEvent.CountryCode;
        fields["category"] = integrationEvent.CategoryKey;
        fields["city"] = integrationEvent.CityName;
        fields["region"] = integrationEvent.RegionName;
        fields["neighbourhood"] = AreaNames.List(null, integrationEvent.CityName, integrationEvent.RegionName);
        fields["listingType"] = integrationEvent.ListingType;
        fields["condition"] = integrationEvent.Condition;

        if (integrationEvent.IsPriceDisclosed && integrationEvent.PriceAmount is { } price)
        {
            fields["price"] = price.ToString(CultureInfo.InvariantCulture);
        }

        return new SavedSearchCandidate(
            integrationEvent.ListingId,
            integrationEvent.Title,
            fields,
            $"/marketplace/{integrationEvent.Slug}");
    }
}

/// <summary>An offer arrived on a listing. Concerns the seller.</summary>
public sealed class OfferCreatedAutomationConsumer
    : AutomationEventConsumer<OfferCreatedIntegrationEvent>
{
    public OfferCreatedAutomationConsumer(AutomationEngine engine) : base(engine) { }

    protected override IEnumerable<AutomationTriggerContext> Translate(
        OfferCreatedIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["amountAbove"] = integrationEvent.Amount.ToString(CultureInfo.InvariantCulture);
        values["priceAbove"] = integrationEvent.Amount.ToString(CultureInfo.InvariantCulture);
        values["priceBelow"] = integrationEvent.Amount.ToString(CultureInfo.InvariantCulture);

        yield return Context(
            "listing.offerReceived",
            integrationEvent.EventId,

            // The seller. The buyer's identity is never carried: an offer is between two people and
            // an automation about it is the seller's own.
            Owners(integrationEvent.SellerId, integrationEvent.SellerUserId),
            $"You received an offer on {integrationEvent.ListingTitle}.",
            integrationEvent.OccurredAt,

            // The date below is the offer's. A reminder of it must not move when the listing is renewed.
            AutomationSubjectKinds.Offer,
            integrationEvent.ListingId,
            integrationEvent.ListingTitle,
            integrationEvent.ExpiresAt,
            null,
            values);
    }
}

/// <summary>
/// A listing sold.
/// <para>
/// Fires <c>savedSearch.availabilityChanged</c>, and the same half of a saved search. The frontend names a
/// <c>ListingStatusChanged</c> contract for it that Marketplace does not publish, and this is the published
/// fact that answers the same question for a member watching something they wanted.
/// </para>
/// </summary>
public sealed class ListingSoldAutomationConsumer
    : SavedSearchConsumer<ListingSoldIntegrationEvent>
{
    private readonly AutomationSubjectHorizonService _horizons;
    private readonly IAutomationReminderRepository _reminders;

    public ListingSoldAutomationConsumer(
        SavedSearchTriggers triggers,
        AutomationEngine engine,
        AutomationSubjectHorizonService horizons,
        IAutomationReminderRepository reminders)
        : base(triggers, engine)
    {
        _horizons = horizons;
        _reminders = reminders;
    }

    protected override SavedSearchSubject Subject => SavedSearchSubject.Marketplace;

    protected override string Change => "availabilityChange";

    /// <summary>
    /// Wave 12: a sale ends two horizons, and both must be cancelled.
    /// <para>
    /// <b>The reservation's, whether or not the listing sold out.</b> Marketplace deliberately does
    /// not publish a cancellation when a reservation completes in a sale — "completion is not
    /// published from here; the listing's own sold event reports it" — so this is the only fact
    /// saying the hold is over, and a reservation-ending horizon left armed would warn a seller about
    /// a reservation that completed.
    /// </para>
    /// <para>
    /// <b>The listing's, only when it sold out.</b> One unit of twenty going is not a listing that
    /// has stopped being shown, and its expiry still matters.
    /// </para>
    /// <para>
    /// The reminders that members set on either go with its horizon (24 Dec 2026).
    /// </para>
    /// </summary>
    protected override async Task HandleAsync(
        ListingSoldIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        await base.HandleAsync(integrationEvent, cancellationToken);

        if (integrationEvent.ReservationId is { } reservationId)
        {
            await _horizons.CancelForSubjectAsync(
                reservationId, "The reservation completed in a sale.", cancellationToken);

            await _reminders.CancelPendingAsync(reservationId, cancellationToken);
        }

        if (integrationEvent.IsSoldOut)
        {
            await _horizons.CancelForSubjectAsync(
                integrationEvent.ListingId, "The listing sold.", cancellationToken);

            await _reminders.CancelPendingAsync(integrationEvent.ListingId, cancellationToken);
        }
    }

    protected override SavedSearchCandidate? ToCandidate(ListingSoldIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // Only a sold-out listing is an availability change worth telling somebody about. One unit of
        // twenty going is not, and neither is a buying request whose owner has found one: there was
        // nothing to buy.
        if (integrationEvent is not
            { IsSoldOut: true, IsListedPublicly: true, IsBuyingRequest: false, Title: { } title })
        {
            return null;
        }

        var fields = Fields();
        fields["country"] = integrationEvent.CountryCode;
        fields["category"] = integrationEvent.CategoryKey;
        fields["city"] = integrationEvent.CityName;
        fields["region"] = integrationEvent.RegionName;
        fields["neighbourhood"] = AreaNames.List(null, integrationEvent.CityName, integrationEvent.RegionName);
        fields["listingStatus"] = "sold";

        return new SavedSearchCandidate(integrationEvent.ListingId, title, fields, null)
        {
            Summary = NoLongerAvailable(title)
        };
    }
}

/// <summary>A housing listing was published.</summary>
public sealed class HousingPublishedAutomationConsumer
    : SavedSearchConsumer<HousingPublishedIntegrationEvent>
{
    public HousingPublishedAutomationConsumer(SavedSearchTriggers triggers, AutomationEngine engine)
        : base(triggers, engine) { }

    protected override SavedSearchSubject Subject => SavedSearchSubject.Housing;

    protected override SavedSearchCandidate? ToCandidate(
        HousingPublishedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.IsListedPublicly is false)
        {
            return null;
        }

        var fields = Fields();
        fields["country"] = integrationEvent.CountryCode;
        fields["city"] = integrationEvent.CityName;
        fields["region"] = integrationEvent.RegionName;
        fields["neighbourhood"] = AreaNames.List(
            integrationEvent.NeighborhoodAreaId,
            integrationEvent.NeighborhoodName,
            integrationEvent.CityName,
            integrationEvent.RegionName);
        fields["accommodationType"] = integrationEvent.AccommodationTypeKey;
        fields["bedrooms"] = integrationEvent.Bedrooms.ToString(CultureInfo.InvariantCulture);
        fields["furnished"] = integrationEvent.FurnishedStatus;
        fields["shortStay"] = integrationEvent.AcceptsShortStay ? "true" : "false";
        fields["studentFriendly"] = integrationEvent.IsStudentFriendly ? "true" : "false";

        if (integrationEvent.IsRentDisclosed && integrationEvent.RentAmount is { } rent)
        {
            fields["rent"] = rent.ToString(CultureInfo.InvariantCulture);
            fields["price"] = rent.ToString(CultureInfo.InvariantCulture);
        }

        return new SavedSearchCandidate(
            integrationEvent.ListingId,
            integrationEvent.Title,
            fields,
            $"/housing/{integrationEvent.Slug}");
    }
}

/// <summary>A housing listing was let. The availability half, as above.</summary>
public sealed class HousingOccupiedAutomationConsumer
    : SavedSearchConsumer<HousingOccupiedIntegrationEvent>
{
    public HousingOccupiedAutomationConsumer(SavedSearchTriggers triggers, AutomationEngine engine)
        : base(triggers, engine) { }

    protected override SavedSearchSubject Subject => SavedSearchSubject.Housing;

    protected override string Change => "availabilityChange";

    protected override SavedSearchCandidate? ToCandidate(
        HousingOccupiedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent is not { IsFullyOccupied: true, IsListedPublicly: true, Title: { } title })
        {
            return null;
        }

        var fields = Fields();
        fields["country"] = integrationEvent.CountryCode;
        fields["city"] = integrationEvent.CityName;
        fields["region"] = integrationEvent.RegionName;
        fields["neighbourhood"] = AreaNames.List(
            integrationEvent.NeighborhoodAreaId,
            integrationEvent.NeighborhoodName,
            integrationEvent.CityName,
            integrationEvent.RegionName);
        fields["accommodationType"] = integrationEvent.AccommodationTypeKey;
        fields["listingStatus"] = "let";

        return new SavedSearchCandidate(integrationEvent.ListingId, title, fields, null)
        {
            Summary = NoLongerAvailable(title)
        };
    }
}

/// <summary>A provider was published.</summary>
public sealed class ProviderPublishedAutomationConsumer
    : SavedSearchConsumer<ProviderPublishedIntegrationEvent>
{
    public ProviderPublishedAutomationConsumer(SavedSearchTriggers triggers, AutomationEngine engine)
        : base(triggers, engine) { }

    protected override SavedSearchSubject Subject => SavedSearchSubject.Providers;

    protected override SavedSearchCandidate? ToCandidate(
        ProviderPublishedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // A provider a member could not have found by searching must not reach a saved search. The
        // publication contract carries the visibility it was published at rather than the answer, so this
        // is the one consumer that compares.
        if (!string.Equals(integrationEvent.Visibility, "Public", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var fields = Fields();
        fields["country"] = integrationEvent.CountryCode;
        fields["category"] = integrationEvent.CategoryKey;
        fields["providerType"] = integrationEvent.ProviderType;
        fields["neighbourhood"] = integrationEvent.AreaId?.ToString("D");

        // What the app saves is `q` and `categoryId` (25 Dec 2026). Neither was here, so no search it saved ever
        // found a business. A category takes in those under it, as it does on the search screen.
        fields["categoryId"] = string.Join(
            ',', integrationEvent.CategoryIds.Append(integrationEvent.CategoryId).Distinct());

        return new SavedSearchCandidate(
            integrationEvent.ProviderId, integrationEvent.Name, fields, null)
        {
            Text = [integrationEvent.Name, integrationEvent.Summary ?? string.Empty, .. integrationEvent.Tags],
            Terms = integrationEvent.CategoryTerms
        };
    }
}

/// <summary>A provider received a review. Concerns the provider's owner.</summary>
public sealed class ProviderReviewAutomationConsumer
    : AutomationEventConsumer<ProviderReviewReceivedIntegrationEvent>
{
    public ProviderReviewAutomationConsumer(AutomationEngine engine) : base(engine) { }

    protected override IEnumerable<AutomationTriggerContext> Translate(
        ProviderReviewReceivedIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["ratingBelow"] = integrationEvent.Rating.ToString(CultureInfo.InvariantCulture);

        yield return Context(
            "provider.reviewReceived",
            integrationEvent.EventId,
            Owners(integrationEvent.ProviderId, integrationEvent.OwnerUserId),

            // The rating, and not the reviewer. Who left it is between them and the provider.
            $"You received a {integrationEvent.Rating}-star review.",
            integrationEvent.OccurredAt,
            "provider",
            integrationEvent.ProviderId,
            null,
            null,
            null,
            values);
    }
}

/// <summary>
/// An event was published.
/// <para>
/// <b>Two things follow from one publication, and one consumer does both</b> — a saved search may
/// match it now, and the event starts at a moment the platform must come back to before. The second
/// is added here rather than in a consumer of its own because
/// <c>No_module_consumes_one_integration_event_twice</c> forbids the second, exactly as the job and
/// listing consumers above record.
/// </para>
/// <para>
/// <b><c>event.startingSoon</c> was published in the catalogue and nothing could fire it.</b> The
/// trigger has been offered to members since Phase 18 — configurable in the builder, and reachable
/// in two taps from an event screen — while the only dated subjects the horizon store knew were a
/// job closing, a listing expiring, a reservation expiring and a viewing scheduled. A member could
/// set a reminder for an event and never be reminded.
/// </para>
/// <para>
/// It is a projection over start times rather than a fact anybody publishes, which is why no
/// integration event was ever going to carry it and why arming a horizon is the shape of the answer.
/// <c>StartsAt</c> is <c>required</c> on this contract, so there is no null case to defend against
/// — unlike a job's <c>ClosingAt</c>, which means "open until the employer closes it".
/// </para>
/// <para>
/// <b>An event that comes back is published again</b> — a hide was lifted, or its host took it out of the archive
/// or the drafts — and it can have another date by then. What was cancelled when it went is set again (24 Dec
/// 2026).
/// </para>
/// </summary>
public sealed class EventPublishedAutomationConsumer
    : SavedSearchConsumer<EventPublishedIntegrationEvent>
{
    private readonly AutomationSubjectHorizonService _horizons;
    private readonly IAutomationReminderRepository _reminders;
    private readonly IClock _clock;

    public EventPublishedAutomationConsumer(
        SavedSearchTriggers triggers,
        AutomationEngine engine,
        AutomationSubjectHorizonService horizons,
        IAutomationReminderRepository reminders,
        IClock clock)
        : base(triggers, engine)
    {
        _horizons = horizons;
        _reminders = reminders;
        _clock = clock;
    }

    protected override SavedSearchSubject Subject => SavedSearchSubject.Events;

    protected override async Task HandleAsync(
        EventPublishedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        await base.HandleAsync(integrationEvent, cancellationToken);

        var audience = EventAudience.For(
            integrationEvent.IsListedPublicly,
            integrationEvent.OrganizerUserId,
            integrationEvent.OrganizationId);

        await _reminders.BringBackAsync(
            integrationEvent.CommunityEventId,
            integrationEvent.StartsAt,
            integrationEvent.EndsAt,
            audience,
            _clock.UtcNow,
            cancellationToken);

        if (audience is null)
        {
            // Nobody it may speak to. A horizon armed by an earlier, public publication must not
            // outlive the event becoming somebody's alone.
            await _horizons.CancelForSubjectAsync(
                integrationEvent.CommunityEventId,
                "Nobody watching may see the event.",
                cancellationToken);

            return;
        }

        var horizonValues = Values();
        horizonValues["country"] = integrationEvent.CountryCode;
        horizonValues["category"] = integrationEvent.CategoryKey;
        horizonValues["city"] = integrationEvent.CityName;

        await _horizons.ArmAsync(
            "event.startingSoon",
            AutomationSubjectKinds.Event,
            integrationEvent.CommunityEventId,
            integrationEvent.Title,
            integrationEvent.StartsAt,
            null,
            // The organizer is not the audience for "this is starting soon" — anybody watching for
            // it is, narrowed by their own conditions. The job consumer above states the same
            // reasoning: reading another module's bookmarks here would be the cross-module read
            // this arrangement exists without. Anybody, that is, when anybody could have found it;
            // otherwise its host — see EventAudience.
            audience,
            horizonValues,
            $"{integrationEvent.Title} is starting soon.",
            bringBack: true,
            cancellationToken);
    }

    /// <summary>
    /// <c>community.eventCreated</c> — 21 Oct 2026: an event the host posted into a community went
    /// live there for the first time.
    /// <para>
    /// <b>On first publication, not on the draft.</b> <c>EventCreated</c> carries the community too,
    /// but a created event is a private draft only its organiser can open; announcing it to a
    /// community — <c>notify.community</c> reaches every member — would put a title in front of
    /// people who could not open the link, and would announce events that are never published at
    /// all. The members' "an event was created in our community" is the moment they can see it.
    /// A republication (an edit, a hide lifted) is not a second creation.
    /// </para>
    /// <para>
    /// The community is the concerned owner, so a community-owned automation matches, and its id
    /// rides in <c>community</c> for the community condition.
    /// </para>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>event.created</c> — the same moment, since 21 Oct 2026.</b> It used to consume
    /// <c>EventCreated</c>, the draft, and run every member's rule on it: a private draft's title went
    /// into strangers' notifications, and events that were never published were announced. The
    /// member-facing promise was always "a new event is posted", so first publication is the honest
    /// moment. The key is unchanged, so saved rules keep working.
    /// </para>
    /// <para>
    /// <b>Who hears it is <see cref="EventAudience"/>'s answer.</b> A public event concerns anybody
    /// watching; a members-only or unlisted one only its host, whose own rule still runs. Both
    /// community triggers below require a public event too: <c>notify.community</c> reaches every
    /// member, and an unlisted or members-only event posted into a community is not one every
    /// member may open.
    /// </para>
    /// </remarks>
    protected override IEnumerable<AutomationTriggerContext> Translate(
        EventPublishedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.IsFirstPublication)
        {
            yield break;
        }

        if (EventAudience.For(
                integrationEvent.IsListedPublicly,
                integrationEvent.OrganizerUserId,
                integrationEvent.OrganizationId) is { } audience)
        {
            var createdValues = Values();
            createdValues["country"] = integrationEvent.CountryCode;
            createdValues["category"] = integrationEvent.CategoryKey;
            createdValues["eventType"] = integrationEvent.CategoryKey;
            createdValues["neighbourhood"] = integrationEvent.NeighborhoodAreaId?.ToString("D");
            createdValues["city"] = integrationEvent.CityName;
            createdValues["dayOfWeek"] = ((int)integrationEvent.StartsAt.DayOfWeek)
                .ToString(CultureInfo.InvariantCulture);
            createdValues["timeOfDay"] = integrationEvent.StartsAt
                .ToString("HH:mm", CultureInfo.InvariantCulture);

            yield return new AutomationTriggerContext
            {
                TriggerKey = "event.created",
                TriggerEventId = $"{integrationEvent.EventId:N}:event.created",
                ConcernedOwnerIds = audience,
                SubjectType = AutomationSubjectKinds.Event,
                SubjectId = integrationEvent.CommunityEventId,
                SubjectTitle = integrationEvent.Title,
                SubjectMoment = integrationEvent.StartsAt,
                SubjectTimeZoneId = integrationEvent.TimeZoneId,
                Summary = $"A new event: {integrationEvent.Title}",
                OccurredAt = integrationEvent.OccurredAt,
                Values = createdValues
            };
        }

        if (!integrationEvent.IsListedPublicly
            || integrationEvent.CommunityId is not { } communityId
            || communityId == Guid.Empty)
        {
            yield break;
        }

        var values = Values();
        values["community"] = communityId.ToString("D");
        values["country"] = integrationEvent.CountryCode;
        values["category"] = integrationEvent.CategoryKey;
        values["eventType"] = integrationEvent.CategoryKey;
        values["neighbourhood"] = integrationEvent.NeighborhoodAreaId?.ToString("D");
        values["dayOfWeek"] = ((int)integrationEvent.StartsAt.DayOfWeek)
            .ToString(CultureInfo.InvariantCulture);
        values["timeOfDay"] = integrationEvent.StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture);

        yield return new AutomationTriggerContext
        {
            TriggerKey = "community.eventCreated",
            TriggerEventId = $"{integrationEvent.EventId:N}:community.eventCreated",
            ConcernedOwnerIds = Owners(communityId),
            SubjectType = AutomationSubjectKinds.Event,
            SubjectId = integrationEvent.CommunityEventId,
            SubjectTitle = integrationEvent.Title,
            SubjectMoment = integrationEvent.StartsAt,
            SubjectTimeZoneId = integrationEvent.TimeZoneId,
            Summary = $"A new event in the community: {integrationEvent.Title}",
            OccurredAt = integrationEvent.OccurredAt,
            Values = values
        };
    }

    protected override SavedSearchCandidate? ToCandidate(
        EventPublishedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // A saved search must never surface an event the member could not have found by searching,
        // and the events search shows a stranger public events only.
        if (!integrationEvent.IsFirstPublication || !integrationEvent.IsListedPublicly)
        {
            return null;
        }

        var fields = Fields();
        fields["country"] = integrationEvent.CountryCode;
        fields["category"] = integrationEvent.CategoryKey;
        fields["city"] = integrationEvent.CityName;
        fields["region"] = integrationEvent.RegionName;
        fields["neighbourhood"] = AreaNames.List(
            integrationEvent.NeighborhoodAreaId,
            integrationEvent.NeighborhoodName,
            integrationEvent.CityName,
            integrationEvent.RegionName);
        fields["attendanceMode"] = integrationEvent.AttendanceMode;
        fields["free"] = integrationEvent.IsFree ? "true" : "false";
        fields["familyFriendly"] = integrationEvent.IsFamilyFriendly ? "true" : "false";
        fields["dayOfWeek"] = ((int)integrationEvent.StartsAt.DayOfWeek)
            .ToString(CultureInfo.InvariantCulture);

        return new SavedSearchCandidate(
            integrationEvent.CommunityEventId,
            integrationEvent.Title,
            fields,
            $"/community-life/event/{integrationEvent.Slug}");
    }
}

/// <summary>A guide was published.</summary>
public sealed class GuidePublishedAutomationConsumer
    : AutomationEventConsumer<GuidePublishedIntegrationEvent>
{
    public GuidePublishedAutomationConsumer(AutomationEngine engine) : base(engine) { }

    protected override IEnumerable<AutomationTriggerContext> Translate(
        GuidePublishedIntegrationEvent integrationEvent)
    {
        // The empty owner set below is everybody, so it has to be a guide that everybody may find.
        if (!integrationEvent.IsFirstPublication || integrationEvent.IsListedPublicly is false)
        {
            yield break;
        }

        var values = Values();
        values["country"] = integrationEvent.CountryCode;
        values["category"] = integrationEvent.CategoryKey;

        yield return Context(
            "guide.published",
            integrationEvent.EventId,
            [],
            $"A new guide: {integrationEvent.Title}",
            integrationEvent.OccurredAt,
            "guide",
            integrationEvent.GuideId,
            integrationEvent.Title,
            null,
            null,
            values);
    }
}

/// <summary>
/// A guide a member saved changed — <c>guide.savedChanged</c>.
/// <para>
/// <b>Until 21 Oct 2026 this passed an empty owner set</b>, which the engine reads as "everybody":
/// every member's "a guide you saved was updated" automation ran on every edit of every guide —
/// including a private draft only its author could open. Two rules now, and either alone reaches
/// nobody:
/// </para>
/// <list type="bullet">
/// <item><b>Only a guide others may read.</b> <c>IsReadableByOthers</c> is the Guides module's own
/// rule (published, Public or Unlisted, not hidden, not deleted); a draft edit, or one to a private
/// or hidden guide, is the author's alone. A message without the field fails closed.</item>
/// <item><b>Only its savers.</b> The Bookmarks module answers who saved it, through
/// <see cref="ISaverDirectory"/>. The member who made the edit is not told about it. With no
/// directory registered, or no saver, nothing runs — never an empty owner set.</item>
/// </list>
/// <para>
/// <b>Bounded at <see cref="MaximumSavers"/>,</b> the most recent savers first, so one edit of a
/// widely saved guide is one bounded read and one bounded owner list for the engine.
/// </para>
/// </summary>
public sealed class GuideUpdatedAutomationConsumer
    : AutomationEventConsumer<GuideUpdatedIntegrationEvent>
{
    /// <summary>The most savers one edit reaches.</summary>
    public const int MaximumSavers = 1_000;

    private readonly IEnumerable<ISaverDirectory> _savers;

    public GuideUpdatedAutomationConsumer(AutomationEngine engine, IEnumerable<ISaverDirectory> savers)
        : base(engine) => _savers = savers;

    /// <summary>Nothing: the owner set needs the saver read in <see cref="HandleAsync"/>.</summary>
    protected override IEnumerable<AutomationTriggerContext> Translate(
        GuideUpdatedIntegrationEvent integrationEvent) => [];

    protected override async Task HandleAsync(
        GuideUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.IsReadableByOthers)
        {
            return;
        }

        var savers = new HashSet<Guid>();

        foreach (var directory in _savers)
        {
            savers.UnionWith(await directory.ListSaversAsync(
                SavedTargetTypes.Guide, integrationEvent.GuideId, MaximumSavers, cancellationToken));
        }

        // Whoever made the edit already knows. Telling them would be their own action announced back.
        if (integrationEvent.ChangedBy is { } editor)
        {
            savers.Remove(editor);
        }

        savers.Remove(Guid.Empty);

        if (savers.Count == 0)
        {
            return;
        }

        await Engine.ObserveAsync(
            Context(
                "guide.savedChanged",
                integrationEvent.EventId,
                [.. savers.Take(MaximumSavers)],
                "A guide you saved was updated.",
                integrationEvent.OccurredAt,
                "guide",
                integrationEvent.GuideId,
                null,
                null,
                null,
                Values()),
            cancellationToken);
    }
}

/// <summary>A guide reached a view milestone. Concerns its author.</summary>
public sealed class GuideMilestoneAutomationConsumer
    : AutomationEventConsumer<GuideViewMilestoneReachedIntegrationEvent>
{
    public GuideMilestoneAutomationConsumer(AutomationEngine engine) : base(engine) { }

    protected override IEnumerable<AutomationTriggerContext> Translate(
        GuideViewMilestoneReachedIntegrationEvent integrationEvent)
    {
        if (integrationEvent.AuthorUserId is not { } author)
        {
            yield break;
        }

        var values = Values();

        // The count is a figure the publishing module computed and published. It is the only analytics
        // condition this module can answer, and it can answer it because it did not have to ask B19.
        values["countAbove"] = integrationEvent.TotalViews.ToString(CultureInfo.InvariantCulture);

        yield return Context(
            "guide.milestoneReached",
            integrationEvent.EventId,
            Owners(author),
            $"Your guide passed {integrationEvent.TotalViews:N0} views.",
            integrationEvent.OccurredAt,
            "guide",
            integrationEvent.GuideId,
            null,
            null,
            null,
            values);
    }
}

/// <summary>A community post was published — the nearest published fact to a community update.</summary>
public sealed class CommunityPostPublishedAutomationConsumer
    : AutomationEventConsumer<CommunityPostPublishedIntegrationEvent>
{
    public CommunityPostPublishedAutomationConsumer(AutomationEngine engine) : base(engine) { }

    protected override IEnumerable<AutomationTriggerContext> Translate(
        CommunityPostPublishedIntegrationEvent integrationEvent)
    {
        // A post the member could not have seen must not reach an automation. Public only.
        if (!string.Equals(integrationEvent.Visibility, "Public", StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        var values = Values();
        values["country"] = integrationEvent.CountryCode;
        values["category"] = integrationEvent.Category;
        values["urgency"] = integrationEvent.Urgency;
        values["neighbourhood"] = integrationEvent.AreaId?.ToString("D");

        yield return Context(
            "community.updatePublished",
            integrationEvent.EventId,
            [],
            "A new community update was posted.",
            integrationEvent.OccurredAt,
            "post",
            integrationEvent.PostId,
            null,
            null,
            null,
            values);
    }
}
