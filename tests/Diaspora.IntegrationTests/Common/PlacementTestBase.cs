using System.Text;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using Diaspora.Modules.Financial.Infrastructure.Hosting;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>A promotion somebody bought, and the payment for it.</summary>
public sealed record BoughtPlacement(Guid Id, Guid Payment, long MinorUnits);

/// <summary>What its buyer sees of a promotion.</summary>
public sealed record SeenPlacement(string? Status, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>
/// Promotions bought and paid for over HTTP, on a clock that a test can move (24 Dec 2026).
/// <para>
/// A payment is made by its provider's own signed report, which needs nobody to be signed in. The platform looks
/// for what is due when a test says so, as it does every hour in production.
/// </para>
/// </summary>
public abstract class PlacementTestBase : IdentityTestCore<PlacementWebApplicationFactory>
{
    protected const string Financial = "/api/v1/financial";

    /// <summary>A week at the top of the search, for something that is for sale.</summary>
    protected const string ItemBoost = "marketplace.listing.boost.7d";

    protected PlacementTestBase(PlacementWebApplicationFactory factory) : base(factory) { }

    protected DateTimeOffset Now => Factory.Clock.UtcNow;

    // ── People ──────────────────────────────────────────────────────────────────────────────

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

    /// <summary>The same, with a seller's profile.</summary>
    protected async Task<ListingPerson> SellerWhoBuysAsync()
    {
        var seller = await BuyerAsync();
        await seller.SellerAsync(PublishedThingsTestDriver.UniqueWords());

        return seller;
    }

    protected async Task<ListingPerson> StaffAsync(string role) =>
        Factory.Person((await SignInAsRoleAsync(role)).Auth);

    // ── Buying and paying ───────────────────────────────────────────────────────────────────

    /// <summary>A promotion that is not paid for yet.</summary>
    protected static async Task<BoughtPlacement> BuyAsync(
        ListingPerson buyer,
        Guid subject,
        string product = ItemBoost,
        MonetizationSubjectType kind = MonetizationSubjectType.MarketplaceListing,
        DateTimeOffset? startsAt = null) =>
        Bought(await SendAsync(buyer, "purchases", new
        {
            productCode = product,
            subjectType = kind.ToString(),
            subjectId = subject,
            methodKind = "Card",
            idempotencyKey = Guid.NewGuid().ToString("N"),
            startsAt
        }));

    /// <summary>More days for one that somebody has. They are not paid for yet.</summary>
    protected static async Task<BoughtPlacement> RenewAsync(ListingPerson buyer, BoughtPlacement placement) =>
        Bought(await SendAsync(
            buyer,
            $"placements/{placement.Id}/renew",
            new { methodKind = "Card", idempotencyKey = Guid.NewGuid().ToString("N") }));

    protected async Task<BoughtPlacement> BuyAndPayAsync(
        ListingPerson buyer,
        Guid subject,
        string product = ItemBoost,
        MonetizationSubjectType kind = MonetizationSubjectType.MarketplaceListing,
        DateTimeOffset? startsAt = null)
    {
        var bought = await BuyAsync(buyer, subject, product, kind, startsAt);
        await PayAsync(bought);

        return bought;
    }

    /// <summary>The provider holds the money, and the platform takes it.</summary>
    protected async Task PayAsync(BoughtPlacement bought)
    {
        (await ProviderReportsAsync("authorized", bought)).Should().Be("Applied");
        await Factory.DrainOutboxAsync();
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

    protected static async Task<JsonElement> SendAsync(ListingPerson person, string path, object? body = null) =>
        await DataAsync(await person.PostAsync($"{Financial}/{path}", body ?? new { }));

    // ── Time ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// It is so much later than when the test began, the platform has looked for what is due, and everybody has
    /// heard of what came of it.
    /// </summary>
    protected async Task AfterAsync(TimeSpan later)
    {
        Factory.Clock.MoveTo(DateTimeOffset.UtcNow + later);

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

    // ── What people see ─────────────────────────────────────────────────────────────────────

    protected static async Task<SeenPlacement> SeenAsync(ListingPerson buyer, BoughtPlacement bought)
    {
        ArgumentNullException.ThrowIfNull(bought);

        var seen = await buyer.GetAsync($"{Financial}/placements/{bought.Id}");

        return new SeenPlacement(
            seen.GetProperty("status").GetString(),
            seen.GetProperty("startsAt").GetDateTimeOffset(),
            seen.GetProperty("endsAt").GetDateTimeOffset());
    }

    protected static async Task<List<string?>> StatusesAsync(ListingPerson buyer, params BoughtPlacement[] bought)
    {
        ArgumentNullException.ThrowIfNull(bought);

        var statuses = new List<string?>();

        foreach (var placement in bought)
        {
            statuses.Add((await SeenAsync(buyer, placement)).Status);
        }

        return statuses;
    }

    /// <summary>What became of the money.</summary>
    protected static async Task<string?> PaymentAsync(ListingPerson buyer, BoughtPlacement bought)
    {
        ArgumentNullException.ThrowIfNull(bought);

        return (await buyer.GetAsync($"{Financial}/payment-intents/{bought.Payment}")).GetProperty("status").GetString();
    }

    /// <summary>What the buyer's list of purchases says about it.</summary>
    protected static async Task<string?> PurchaseAsync(ListingPerson buyer, BoughtPlacement bought) =>
        (await buyer.GetAsync($"{Financial}/purchases")).EnumerateArray()
        .Single(row => row.GetProperty("paymentIntentId").GetGuid() == bought.Payment)
        .GetProperty("status").GetString();

    /// <summary>Until when the suggestions put something forward because somebody pays for that, or null.</summary>
    protected async Task<DateTimeOffset?> ForwardUntilAsync(Guid thing)
    {
        var known = await Factory.ReadAsync(db => db.Set<RecommendationCandidate>().AsNoTracking()
            .SingleAsync(row => row.Target.TargetId == thing));

        return known.IsPromotedAt(Now) ? known.PromotedUntil : null;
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

    private static BoughtPlacement Bought(JsonElement purchase) => new(
        purchase.GetProperty("placement").GetProperty("placementId").GetGuid(),
        purchase.GetProperty("paymentIntentId").GetGuid(),
        purchase.GetProperty("paid").GetProperty("minorUnits").GetInt64());
}
