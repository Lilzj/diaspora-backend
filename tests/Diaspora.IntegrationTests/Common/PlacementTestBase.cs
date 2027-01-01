using System.Net;
using System.Text;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using Diaspora.Modules.Financial.Infrastructure.Hosting;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>Something that somebody can pay to promote.</summary>
public sealed record PromotedThing(MonetizationSubjectType Kind, Guid Id);

/// <summary>A promotion that somebody bought, and the payment for it. A free one has no payment.</summary>
public sealed record BoughtPlacement(Guid Id, Guid Payment, long MinorUnits);

/// <summary>
/// Promotions bought and paid for over HTTP, on a clock that a test can set back (24 Dec 2026).
/// <para>
/// A payment is made by its provider's own signed report, and the platform looks for what is due when a test says so,
/// as it does every hour in production.
/// </para>
/// </summary>
public abstract class PlacementTestBase : IdentityTestCore<PlacementWebApplicationFactory>
{
    protected const string Financial = "/api/v1/financial";

    /// <summary>A month higher up in search, for something that is for sale. The usual one is a week.</summary>
    protected const string ItemMonth = "marketplace.listing.premium.30d";

    private const string Moderation = "/api/v1/trust/moderation";

    protected PlacementTestBase(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── People and things ───────────────────────────────────────────────────────────────────

    /// <summary>A member who can buy.</summary>
    protected async Task<ListingPerson> BuyerAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        using var scope = Factory.Services.CreateScope();
        var identities = scope.ServiceProvider.GetRequiredService<FinancialIdentityService>();

        await identities.ActivateAsync(
            await identities.GetOrCreateAsync(auth.User.Id, FinancialAccountType.Personal, "USD"));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return Factory.Person(auth);
    }

    protected async Task<ListingPerson> StaffAsync(string role) =>
        Factory.Person((await SignInAsRoleAsync(role)).Auth);

    /// <summary>Somebody who can buy, and two things they sell. The suggestions know both by now.</summary>
    protected async Task<(ListingPerson Seller, PromotedThing Bicycle, PromotedThing Lamp)> SellerOfTwoAsync()
    {
        var seller = await BuyerAsync();
        await seller.SellerAsync("Amara");

        var bicycle = await seller.ItemAsync("Bicycle");
        var lamp = await seller.ItemAsync("Lamp");
        await Factory.DrainOutboxAsync();

        return (
            seller,
            new PromotedThing(MonetizationSubjectType.MarketplaceListing, bicycle),
            new PromotedThing(MonetizationSubjectType.MarketplaceListing, lamp));
    }

    // ── Buying and paying ───────────────────────────────────────────────────────────────────

    /// <summary>A promotion that is not paid for yet, unless it costs nothing.</summary>
    protected static async Task<BoughtPlacement> BuyAsync(
        ListingPerson buyer, PromotedThing thing, DateTimeOffset? startsAt = null, string? product = null, string? code = null) =>
        await BoughtAsync(await OrderAsync(buyer, thing, startsAt, product, code));

    /// <summary>The same, when it may be refused. An order that is sent twice has the same key both times.</summary>
    protected static Task<HttpResponseMessage> OrderAsync(
        ListingPerson buyer,
        PromotedThing thing,
        DateTimeOffset? startsAt = null,
        string? product = null,
        string? code = null,
        string? key = null)
    {
        ArgumentNullException.ThrowIfNull(thing);

        return buyer.PostAsync($"{Financial}/purchases", new
        {
            productCode = product ?? ShortestFor(thing.Kind),
            subjectType = thing.Kind.ToString(),
            subjectId = thing.Id,
            methodKind = "Card",
            idempotencyKey = key ?? Guid.NewGuid().ToString("N"),
            promotionCode = code,
            startsAt
        });
    }

    /// <summary>What an order that had to succeed answered.</summary>
    protected static async Task<BoughtPlacement> BoughtAsync(HttpResponseMessage answer) => Bought(await DataAsync(answer));

    /// <summary>An order that is in order answers with what was made, and one that is not says why.</summary>
    protected static async Task ShouldBeRefusedAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        ArgumentNullException.ThrowIfNull(answer);

        var body = await answer.Content.ReadAsStringAsync();

        answer.StatusCode.Should().Be(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    protected async Task<BoughtPlacement> BuyAndPayAsync(
        ListingPerson buyer, PromotedThing thing, DateTimeOffset? startsAt = null, string? product = null)
    {
        var bought = await BuyAsync(buyer, thing, startsAt, product);
        await PayAsync(bought);

        return bought;
    }

    /// <summary>As many days again for a promotion that somebody has. They are not paid for yet.</summary>
    protected static async Task<BoughtPlacement> RenewAsync(ListingPerson buyer, BoughtPlacement placement) =>
        await BoughtAsync(await OrderMoreDaysAsync(buyer, placement));

    /// <summary>The same, when it may be refused, or with the days of another product.</summary>
    protected static Task<HttpResponseMessage> OrderMoreDaysAsync(
        ListingPerson buyer, BoughtPlacement placement, string? product = null, string? key = null)
    {
        ArgumentNullException.ThrowIfNull(placement);

        return buyer.PostAsync(
            $"{Financial}/placements/{placement.Id}/renew",
            new { productCode = product, methodKind = "Card", idempotencyKey = key ?? Guid.NewGuid().ToString("N") });
    }

    protected static object ByCard() => new { methodKind = "Card", idempotencyKey = Guid.NewGuid().ToString("N") };

    /// <summary>The provider holds the money, and the platform takes it.</summary>
    protected async Task PayAsync(BoughtPlacement bought)
    {
        (await ProviderReportsAsync("authorized", bought)).Should().Be("Applied");
        await Factory.DrainOutboxAsync();
    }

    protected static async Task CallOffAsync(ListingPerson buyer, BoughtPlacement bought)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        ArgumentNullException.ThrowIfNull(bought);

        await DataAsync(await buyer.Client.DeleteAsync($"{Financial}/placements/{bought.Id}"));
    }

    /// <summary>What the provider says about a payment, signed as it signs, and what the platform made of it.</summary>
    protected async Task<string?> ProviderReportsAsync(string what, BoughtPlacement bought)
    {
        ArgumentNullException.ThrowIfNull(bought);

        var body = JsonSerializer.Serialize(new
        {
            eventKind = what,
            externalReference = bought.Payment.ToString(),
            eventId = Guid.NewGuid().ToString("N"),
            amountMinorUnits = bought.MinorUnits,
            currency = "USD"
        });

        using var provider = Factory.CreateClient();
        using var report = new HttpRequestMessage(
            HttpMethod.Post, $"{Financial}/webhooks/{SimulatedPaymentGateway.ProviderName}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        report.Headers.Add(SimulatedPaymentWebhookProcessor.SignatureHeader, SimulatedPaymentWebhookProcessor.Sign(body));

        return (await DataAsync(await provider.SendAsync(report))).GetProperty("outcome").GetString();
    }

    // ── Time ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Does something as if it was that long ago, so that the rest of a test happens today. A member stays signed in
    /// that way: their session is checked against the same clock.
    /// </summary>
    protected async Task<T> AgoAsync<T>(TimeSpan ago, Func<Task<T>> what)
    {
        ArgumentNullException.ThrowIfNull(what);

        Factory.Clock.MoveTo(DateTimeOffset.UtcNow - ago);

        try
        {
            return await what();
        }
        finally
        {
            Factory.Clock.Reset();
        }
    }

    /// <summary>The platform looks for what is due, and everybody hears what came of it.</summary>
    protected async Task PlatformLooksAsync()
    {
        var sweeps = Factory.Services.GetServices<IHostedService>().OfType<FinancialSweep>().ToList();

        await sweeps.OfType<PaymentExpirySweep>().Single().RunOnceAsync();
        await sweeps.OfType<ExpiryNoticeSweep>().Single().RunOnceAsync();
        await sweeps.OfType<PlacementLifecycleSweep>().Single().RunOnceAsync();
        await Factory.DrainOutboxAsync();
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    // ── What staff do ───────────────────────────────────────────────────────────────────────

    /// <summary>Staff take something out of sight while they look into it. Says which case it is.</summary>
    protected async Task<Guid> HideAsync(string contentType, PromotedThing thing)
    {
        ArgumentNullException.ThrowIfNull(thing);

        const string why = "The name belongs to somebody else.";
        var staff = await StaffAsync("Moderator");
        var reported = await staff.MakeAsync(
            $"{Moderation}/cases",
            new { contentType, contentId = thing.Id, reasonCode = "Impersonation", note = why },
            "itemId");
        await DecideAsync(staff, reported, "HidePendingReview", why);

        return reported;
    }

    /// <summary>Whoever it belongs to asks for another look, and somebody else on the staff puts it back.</summary>
    protected async Task PutBackAsync(ListingPerson owner, Guid reported)
    {
        await owner.SendAsync($"{Moderation}/cases/{reported}/review-request", new { });
        await DecideAsync(await StaffAsync("Moderator"), reported, "Restore", "They have shown that the name is theirs.");
    }

    private async Task DecideAsync(ListingPerson staff, Guid reported, string outcome, string note)
    {
        await staff.SendAsync($"{Moderation}/queue/{reported}/assign", new { });
        await staff.SendAsync(
            $"{Moderation}/queue/{reported}/decision", new { outcome, reasonCode = "Impersonation", note });
        await Factory.DrainOutboxAsync();
    }

    // ── What people see ─────────────────────────────────────────────────────────────────────

    /// <summary>What the buyer reads about each of some promotions.</summary>
    protected static Task<List<string?>> StatusesAsync(ListingPerson buyer, params BoughtPlacement[] bought) =>
        ReadEachAsync(buyer, bought, one => $"placements/{one.Id}");

    /// <summary>What became of the money for each.</summary>
    protected static Task<List<string?>> PaymentsAsync(ListingPerson buyer, params BoughtPlacement[] bought) =>
        ReadEachAsync(buyer, bought, one => $"payment-intents/{one.Payment}");

    /// <summary>What the buyer's list of purchases says about each.</summary>
    protected static async Task<List<string?>> PurchasesAsync(ListingPerson buyer, params BoughtPlacement[] bought)
    {
        var purchases = (await buyer.GetAsync($"{Financial}/purchases")).EnumerateArray().ToList();

        return
        [
            .. bought.Select(one => purchases.Single(row => PaymentOf(row) == one.Payment).GetProperty("status").GetString())
        ];
    }

    /// <summary>For how many more days the suggestions put something forward because somebody pays for that.</summary>
    protected async Task<double> DaysForwardAsync(PromotedThing thing)
    {
        ArgumentNullException.ThrowIfNull(thing);

        var card = await Factory.ReadAsync(db => db.Set<RecommendationCandidate>().AsNoTracking()
            .SingleAsync(row => row.Target.TargetId == thing.Id));
        var now = DateTimeOffset.UtcNow;

        return card.IsPromotedAt(now) && card.PromotedUntil is { } until ? Math.Round((until - now).TotalDays, 1) : 0;
    }

    /// <summary>What a buyer was told about promotions, oldest first.</summary>
    protected async Task<List<string>> ToldAsync(ListingPerson buyer)
    {
        ArgumentNullException.ThrowIfNull(buyer);

        return
        [
            .. (await Factory.NoticesAsync(buyer.Id))
                .Where(notice => notice.TemplateKey.StartsWith("billing.placement.", StringComparison.Ordinal))
                .Select(notice => notice.Title)
        ];
    }

    private static async Task<List<string?>> ReadEachAsync(
        ListingPerson buyer, BoughtPlacement[] bought, Func<BoughtPlacement, string> where)
    {
        var statuses = new List<string?>();

        foreach (var one in bought)
        {
            statuses.Add((await buyer.GetAsync($"{Financial}/{where(one)}")).GetProperty("status").GetString());
        }

        return statuses;
    }

    private static BoughtPlacement Bought(JsonElement purchase) => new(
        purchase.GetProperty("placement").GetProperty("placementId").GetGuid(),
        PaymentOf(purchase),
        purchase.GetProperty("paid").GetProperty("minorUnits").GetInt64());

    private static Guid PaymentOf(JsonElement purchase) =>
        purchase.TryGetProperty("paymentIntentId", out var payment) && payment.ValueKind == JsonValueKind.String
            ? payment.GetGuid()
            : Guid.Empty;

    /// <summary>The shortest promotion that is sold for a kind of thing.</summary>
    private static string ShortestFor(MonetizationSubjectType kind) => kind switch
    {
        MonetizationSubjectType.MarketplaceListing => "marketplace.listing.boost.7d",
        MonetizationSubjectType.Job => "jobs.posting.boost.14d",
        MonetizationSubjectType.HousingListing => "housing.listing.highlight.14d",
        MonetizationSubjectType.Provider => "providers.profile.featured.30d",
        MonetizationSubjectType.Organization => "organizations.profile.featured.30d",
        MonetizationSubjectType.Event => "events.listing.featured.14d",
        MonetizationSubjectType.Guide => "guides.promotion.30d",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Nothing is sold to promote that.")
    };
}
