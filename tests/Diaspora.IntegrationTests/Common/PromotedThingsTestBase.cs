using System.Net.Http.Json;
using Diaspora.Contracts.Providers.V1;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Infrastructure.Hosting;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Everything that somebody can pay to promote, put up the way a member does it, who else can look after it, and every
/// way for it to go away (1 Jan 2027).
/// </summary>
public abstract class PromotedThingsTestBase : PlacementTestBase
{
    protected const string CommunityLife = "/api/v1/community-life";

    protected PromotedThingsTestBase(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── Putting something up ────────────────────────────────────────────────────────────────

    protected static async Task<PromotedThing> PublishAsync(ListingPerson owner, string thing)
    {
        var words = PublishedThingsTestDriver.UniqueWords();

        return thing switch
        {
            "job" => new PromotedThing(MonetizationSubjectType.Job, await owner.PublishJobAsync(words)),
            "event" => new PromotedThing(MonetizationSubjectType.Event, await owner.PublishEventAsync(words)),
            "home" => new PromotedThing(MonetizationSubjectType.HousingListing, await owner.PublishHomeAsync(words)),
            "item" => new PromotedThing(MonetizationSubjectType.MarketplaceListing, await owner.PublishListingAsync(words)),
            "business" => new PromotedThing(MonetizationSubjectType.Provider, await owner.PublishBusinessAsync(words)),
            "organisation" => new PromotedThing(
                MonetizationSubjectType.Organization, await owner.PublishOrganisationAsync(words)),
            "guide" => new PromotedThing(MonetizationSubjectType.Guide, await owner.PublishGuideAsync(words)),
            _ => throw new ArgumentOutOfRangeException(nameof(thing), thing, "Nobody can promote that.")
        };
    }

    /// <summary>The same, and nobody else can see it yet.</summary>
    protected static async Task<PromotedThing> DraftAsync(ListingPerson owner, string thing)
    {
        var words = PublishedThingsTestDriver.UniqueWords();

        switch (thing)
        {
            case "job":
                return new PromotedThing(MonetizationSubjectType.Job, await owner.DraftJobAsync(words));
            case "event":
                return new PromotedThing(MonetizationSubjectType.Event, await owner.DraftEventAsync(words));
            case "home":
                await owner.LandlordAsync(words);
                return new PromotedThing(MonetizationSubjectType.HousingListing, await owner.HomeAsync(words, publish: false));
            case "item":
                await owner.SellerAsync(words);
                return new PromotedThing(MonetizationSubjectType.MarketplaceListing, await owner.ItemAsync(words, publish: false));
            case "business":
                return new PromotedThing(MonetizationSubjectType.Provider, await owner.DraftBusinessAsync(words));
            case "organisation":
                return new PromotedThing(MonetizationSubjectType.Organization, await owner.DraftOrganisationAsync(words));
            case "guide":
                return new PromotedThing(MonetizationSubjectType.Guide, await owner.DraftGuideAsync(words));
            default:
                throw new ArgumentOutOfRangeException(nameof(thing), thing, "Nobody can promote that.");
        }
    }

    /// <summary>Puts up something that was only written.</summary>
    protected static async Task PutUpAsync(ListingPerson owner, PromotedThing thing)
    {
        ArgumentNullException.ThrowIfNull(thing);

        await (thing.Kind switch
        {
            MonetizationSubjectType.Provider => ChangeBusinessAsync(owner, thing, "Active"),
            MonetizationSubjectType.Job => owner.SendAsync($"{At(thing)}/publish", new { openImmediately = true }),
            MonetizationSubjectType.MarketplaceListing =>
                owner.SendAsync($"{At(thing)}/publish", new { activateImmediately = true }),
            MonetizationSubjectType.Guide => owner.SendAsync($"{At(thing)}/publish", new { revisionNotes = "First edition." }),
            _ => owner.SendAsync($"{At(thing)}/publish", new { })
        });
    }

    // ── Who looks after it with its owner ───────────────────────────────────────────────────

    /// <summary>
    /// Somebody gets a role in the business, the employer or the organisation behind something. Only an organisation has
    /// a route for that so far.
    /// </summary>
    protected async Task JoinAsync(ListingPerson owner, ListingPerson colleague, PromotedThing thing, string role)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(colleague);
        ArgumentNullException.ThrowIfNull(thing);

        switch (thing.Kind)
        {
            case MonetizationSubjectType.Provider:
                await Factory.ChangeAsync(async db =>
                    (await db.Set<Provider>().Include(row => row.Members).SingleAsync(row => row.Id == ProviderId.From(thing.Id)))
                    .AddMember(
                        ProviderMembershipId.New(),
                        UserId.From(colleague.Id),
                        Enum.Parse<ProviderRole>(role),
                        DateTimeOffset.UtcNow,
                        UserId.From(owner.Id))
                    .IsSuccess.Should().BeTrue());
                break;

            case MonetizationSubjectType.Job:
                await Factory.ChangeAsync(async db =>
                {
                    var job = await db.Set<JobPosting>().SingleAsync(row => row.Id == JobPostingId.From(thing.Id));
                    var employer = await db.Set<EmployerProfile>().SingleAsync(row => row.Id == job.EmployerId);

                    employer.AddMember(
                            UserId.From(colleague.Id), Enum.Parse<EmployerMemberRole>(role), DateTimeOffset.UtcNow)
                        .IsSuccess.Should().BeTrue();
                });
                break;

            case MonetizationSubjectType.Organization:
                var members = $"{At(thing)}/members";
                var membership = await owner.MakeAsync(
                    $"{members}/invitations", new { memberUserId = colleague.Id, role }, "membershipId");
                await colleague.SendAsync($"{members}/{membership}/decision", new { approve = true });
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(thing), thing.Kind, "Only its owner looks after that.");
        }
    }

    // ── How it goes away ────────────────────────────────────────────────────────────────────

    protected async Task LeaveAsync(ListingPerson owner, PromotedThing thing, string what)
    {
        ArgumentNullException.ThrowIfNull(thing);

        var at = At(thing);

        await (what switch
        {
            "is removed" => owner.SendAsync($"{at}/archive", new { }),
            "is deleted" => DeleteAsync(owner, at),
            "is called off" => owner.SendAsync($"{at}/cancel", new { reason = "The hall is flooded." }),
            "is over" => TakePlaceAsync(thing),
            "is filled" => owner.SendAsync($"{at}/close", new { outcome = "filled" }),
            "is let" => owner.SendAsync($"{at}/occupied", new { units = 1 }),
            "is sold" => (await BuyerAsync()).BuyItemAsync(owner, thing.Id),
            "is closed for good" => ChangeBusinessAsync(owner, thing, "Archived"),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not a way for that to go away.")
        });
    }

    private static async Task DeleteAsync(ListingPerson owner, string at) =>
        await DataAsync(await owner.Client.DeleteAsync(at));

    protected static async Task ChangeBusinessAsync(ListingPerson owner, PromotedThing business, string status) =>
        await DataAsync(await owner.Client.PutAsJsonAsync($"{At(business)}/status", new { status }, JsonOptions));

    /// <summary>An event was yesterday, and the platform has looked since.</summary>
    private async Task TakePlaceAsync(PromotedThing thing)
    {
        await RunOutAsync(thing);
        await Factory.Services.GetServices<IHostedService>().OfType<CommunityLifeLifecycleSweep>().Single().SweepAsync();
    }

    /// <summary>The last day of something was yesterday, and the platform has not looked since.</summary>
    protected async Task RunOutAsync(PromotedThing thing)
    {
        ArgumentNullException.ThrowIfNull(thing);

        var yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        var before = yesterday.AddDays(-1);

        await Factory.ChangeAsync(async db =>
        {
            switch (thing.Kind)
            {
                case MonetizationSubjectType.Event:
                    var held = await db.Set<CommunityEvent>().SingleAsync(row => row.Id == CommunityEventId.From(thing.Id));
                    var schedule = held.Schedule.Reschedule(yesterday, yesterday.AddHours(3));

                    held.Reschedule(schedule.Value, baseRevision: null, changedBy: null, yesterday)
                        .IsSuccess.Should().BeTrue();
                    break;

                case MonetizationSubjectType.Job:
                    var job = await db.Set<JobPosting>().SingleAsync(row => row.Id == JobPostingId.From(thing.Id));

                    job.SetClosingDate(yesterday, before, baseRevision: null).IsSuccess.Should().BeTrue();
                    break;

                case MonetizationSubjectType.MarketplaceListing:
                    var item = await db.Set<MarketplaceListing>()
                        .SingleAsync(row => row.Id == MarketplaceListingId.From(thing.Id));

                    item.SetExpiry(yesterday, before, baseRevision: null).IsSuccess.Should().BeTrue();
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(thing), thing.Kind, "That has no last day.");
            }
        });
    }

    // ── Whoever is behind it ────────────────────────────────────────────────────────────────

    /// <summary>Staff bar somebody from recruiting, letting or selling, or let them again. What they put up stays.</summary>
    protected async Task BarAsync(PromotedThing thing, bool bar)
    {
        ArgumentNullException.ThrowIfNull(thing);

        var (staff, now) = (UserId.New(), DateTimeOffset.UtcNow);

        await Factory.ChangeAsync(async db =>
        {
            switch (thing.Kind)
            {
                case MonetizationSubjectType.Job:
                    var job = await db.Set<JobPosting>().SingleAsync(row => row.Id == JobPostingId.From(thing.Id));
                    var employer = await db.Set<EmployerProfile>().SingleAsync(row => row.Id == job.EmployerId);

                    (bar ? employer.Suspend("Asks for fees.", staff, now) : employer.Reinstate(staff, now))
                        .IsSuccess.Should().BeTrue();
                    break;

                case MonetizationSubjectType.HousingListing:
                    var home = await db.Set<HousingListing>().SingleAsync(row => row.Id == HousingListingId.From(thing.Id));
                    var landlord = await db.Set<LandlordProfile>().SingleAsync(row => row.Id == home.LandlordId);

                    if (bar)
                    {
                        landlord.Suspend("Asks for fees.", staff, now);
                    }
                    else
                    {
                        landlord.Reinstate(staff, now);
                    }

                    break;

                case MonetizationSubjectType.MarketplaceListing:
                    var item = await db.Set<MarketplaceListing>()
                        .SingleAsync(row => row.Id == MarketplaceListingId.From(thing.Id));
                    var seller = await db.Set<SellerProfile>().SingleAsync(row => row.Id == item.SellerId);

                    (bar ? seller.Suspend("Asks for fees.", staff, now) : seller.Reinstate(staff, now))
                        .IsSuccess.Should().BeTrue();
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(thing), thing.Kind, "Nobody is barred from that.");
            }
        });
    }

    private static string At(PromotedThing thing) => thing.Kind switch
    {
        MonetizationSubjectType.Job => $"/api/v1/jobs/{thing.Id}",
        MonetizationSubjectType.Event => $"{CommunityLife}/events/{thing.Id}",
        MonetizationSubjectType.HousingListing => $"{Housing}/listings/{thing.Id}",
        MonetizationSubjectType.MarketplaceListing => $"{Marketplace}/listings/{thing.Id}",
        MonetizationSubjectType.Provider => $"/api/v1/providers/{thing.Id}",
        MonetizationSubjectType.Organization => $"{CommunityLife}/organizations/{thing.Id}",
        MonetizationSubjectType.Guide => $"/api/v1/guides/{thing.Id}",
        _ => throw new ArgumentOutOfRangeException(nameof(thing), thing.Kind, "Nobody can promote that.")
    };
}
