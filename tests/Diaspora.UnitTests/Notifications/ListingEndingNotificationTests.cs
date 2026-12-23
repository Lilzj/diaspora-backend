using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Modules.Notifications.Application.Consumers;
using Diaspora.Modules.Notifications.Application.Consumers.Housing;
using Diaspora.Modules.Notifications.Application.Consumers.Marketplace;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

// Both modules publish a contract with this name.
using HousingReservationCancelled = Diaspora.Contracts.Housing.V1.Events.ReservationCancelledIntegrationEvent;
using MarketplaceReservationCancelled = Diaspora.Contracts.Marketplace.V1.Events.ReservationCancelledIntegrationEvent;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What ends a viewing, a request for a home, an offer and a reservation, and who hears of it — 22 Dec 2026, PR 5b.
/// <para>
/// A viewing called off was recorded and announced to nobody, and its reminder still went out three hours before.
/// It now reaches the one person who did not cause it, in words that name the home and no other member; and a
/// request nobody had agreed to is worded as the request it was.
/// </para>
/// <para>
/// The same for something for sale: an offer the buyer took back, one that ended because the item sold or the seller
/// left, and a reservation either side called off. A seller's refusal still tells nobody, and neither does time.
/// </para>
/// <para>
/// And a request for a home: the seeker used to be told that it had ended when they had ended it themselves, and the
/// landlord who was keeping the home for them was told nothing.
/// </para>
/// </summary>
public sealed class ListingEndingNotificationTests
{
    private const string Mauritius = "Indian/Mauritius";
    private const string Flat = "Sunny flat in Quatre Bornes";
    private const string Corolla = "Toyota Corolla 2018";

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    /// <summary>13:30 on Tue 22 Dec in Mauritius.</summary>
    private static readonly DateTimeOffset Appointment = new(2026, 12, 22, 9, 30, 0, TimeSpan.Zero);

    private static readonly Guid Seeker = Guid.NewGuid();
    private static readonly Guid Landlord = Guid.NewGuid();
    private static readonly Guid Buyer = Guid.NewGuid();
    private static readonly Guid Seller = Guid.NewGuid();
    private static readonly Guid Subject = Guid.NewGuid();

    // ── A viewing that was agreed ────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_viewing_the_landlord_calls_off_tells_the_seeker_and_takes_back_the_reminder()
    {
        var sent = await ViewingAsync(Viewing(by: Landlord));

        ShouldTell(sent, Seeker, "seeker");
        sent.CalledOff.Should().Equal((Seeker, "Housing", "viewing", Subject.ToString()));
    }

    [Fact]
    public async Task One_the_seeker_calls_off_tells_the_landlord_and_still_takes_back_the_seekers_reminder()
    {
        var sent = await ViewingAsync(Viewing(by: Seeker));

        ShouldTell(sent, Landlord, "landlord");
        sent.CalledOff.Should().Equal((Seeker, "Housing", "viewing", Subject.ToString()));
    }

    [Fact]
    public async Task One_that_ends_because_the_landlord_left_reads_as_any_other_that_is_off() =>
        ShouldTell(await ViewingAsync(Viewing(by: null) with { LandlordClosed = true }), Seeker, "seeker");

    [Fact]
    public async Task One_whose_time_has_passed_tells_nobody()
    {
        foreach (var by in new[] { Landlord, Seeker })
        {
            (await ViewingAsync(Viewing(by) with { ScheduledFor = Now.AddHours(-1) })).Triggers.Should().BeEmpty();
        }
    }

    // ── A request nobody had agreed to ───────────────────────────────────────────────────────

    /// <summary>In other words than a viewing that is off: nobody was going anywhere, and this is the answer.</summary>
    [Fact]
    public async Task A_request_the_landlord_turns_down_tells_the_seeker_so() =>
        ShouldTell(await ViewingAsync(Viewing(by: Landlord) with { ScheduledFor = null }), Seeker, "seeker-request");

    [Fact]
    public async Task One_the_seeker_takes_back_tells_the_landlord() =>
        ShouldTell(await ViewingAsync(Viewing(by: Seeker) with { ScheduledFor = null }), Landlord, "landlord-request");

    [Fact]
    public async Task One_nobody_is_left_to_answer_is_not_called_declined() =>
        ShouldTell(
            await ViewingAsync(Viewing(by: null) with { ScheduledFor = null, LandlordClosed = true }),
            Seeker,
            "seeker-request-landlord-closed");

    // ── What tells nobody ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Both sides were there for these, or time ran out. The reminder goes all the same: a visit marked as over
    /// before its hour needs no reminding.
    /// </summary>
    [Theory]
    [InlineData("Completed")]
    [InlineData("NoShow")]
    [InlineData("Expired")]
    public async Task Any_other_ending_sends_nothing_and_takes_back_the_reminder(string outcome)
    {
        var sent = await ViewingAsync(Viewing(by: Landlord) with { Outcome = outcome });

        sent.Triggers.Should().BeEmpty();
        sent.CalledOff.Should().ContainSingle();
    }

    /// <summary>One published before the contract had these fields cannot say which home it was, or who ended it.</summary>
    [Fact]
    public async Task One_published_before_it_could_name_the_home_tells_nobody()
    {
        var old = Viewing(by: null) with { ListingTitle = null, LandlordUserId = null, ScheduledFor = null };

        (await ViewingAsync(old)).Triggers.Should().BeEmpty();
        (await ViewingAsync(old with { ListingTitle = Flat })).Triggers.Should().BeEmpty();
        (await ViewingAsync(Viewing(by: Seeker) with { LandlordUserId = null })).Triggers.Should().BeEmpty();
    }

    // ── A request for a home ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_request_the_seeker_takes_back_tells_the_landlord_and_not_the_seeker()
    {
        var sent = await RequestAsync(Request("Cancelled", by: Seeker));

        ShouldTell(sent, Landlord, "landlord");
        sent.Triggers[0].SubjectId.Should().Be(Subject.ToString(), "a second seeker's is a second message about one home");
    }

    /// <summary>As it always was, in the words it always had.</summary>
    [Theory]
    [InlineData("Declined")]
    [InlineData("Cancelled")]
    public async Task One_the_landlord_ends_tells_the_seeker(string outcome) =>
        ShouldTell(await RequestAsync(Request(outcome, by: Landlord)), Seeker, "seeker");

    [Fact]
    public async Task One_that_runs_out_tells_the_seeker() =>
        ShouldTell(await RequestAsync(Request("Expired", by: null)), Seeker, "seeker");

    [Fact]
    public async Task One_that_ends_because_the_landlord_left_says_that_instead() =>
        ShouldTell(
            await RequestAsync(Request("Cancelled", by: null) with { LandlordClosed = true }),
            Seeker,
            "seeker-landlord-closed");

    /// <summary>One published before the contract had these fields: the landlord cannot be found, the seeker can.</summary>
    [Fact]
    public async Task One_published_before_it_could_name_the_landlord_tells_only_a_seeker_who_did_not_end_it()
    {
        var old = Request("Cancelled", by: Seeker) with { ListingTitle = null, LandlordUserId = null };

        (await RequestAsync(old)).Triggers.Should().BeEmpty();
        ShouldTell(await RequestAsync(old with { CancelledBy = Landlord }), Seeker, "seeker");
    }

    // ── An offer ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_offer_the_buyer_takes_back_tells_the_seller() =>
        ShouldTell(await OfferAsync(Offer("Withdrawn", by: Buyer)), Seller, "seller");

    [Fact]
    public async Task One_that_ends_because_the_item_sold_or_the_seller_left_tells_the_buyer_which()
    {
        ShouldTell(await OfferAsync(Offer("Withdrawn", by: Seller) with { ItemSold = true }), Buyer, "buyer-item-sold");
        ShouldTell(
            await OfferAsync(Offer("Withdrawn", by: null) with { SellerClosed = true }), Buyer, "buyer-seller-closed");
    }

    /// <summary>
    /// On purpose, and as it was before anybody listened for this: a refusal is on the buyer's own list of offers.
    /// </summary>
    [Fact]
    public async Task An_ordinary_refusal_tells_nobody_and_neither_does_a_seller_who_takes_theirs_back_or_time()
    {
        (await OfferAsync(Offer("Rejected", by: Seller))).Triggers.Should().BeEmpty();
        (await OfferAsync(Offer("Rejected", by: Buyer))).Triggers.Should().BeEmpty();
        (await OfferAsync(Offer("Withdrawn", by: Seller))).Triggers.Should().BeEmpty();
        (await OfferAsync(Offer("Expired", by: null))).Triggers.Should().BeEmpty();
    }

    // ── A reservation of something for sale ──────────────────────────────────────────────────

    [Fact]
    public async Task A_reservation_tells_the_side_that_did_not_call_it_off()
    {
        ShouldTell(await ReservationAsync(Reservation(by: Seller)), Buyer, "buyer");
        ShouldTell(await ReservationAsync(Reservation(by: Buyer)), Seller, "seller");
        ShouldTell(
            await ReservationAsync(Reservation(by: null) with { SellerClosed = true }), Buyer, "buyer-seller-closed");
    }

    [Fact]
    public async Task One_that_ran_out_of_time_tells_nobody() =>
        (await ReservationAsync(Reservation(by: null) with { WasExpired = true })).Triggers.Should().BeEmpty();

    /// <summary>One published before the contracts had these fields, or about a listing that has been deleted.</summary>
    [Fact]
    public async Task One_that_cannot_say_what_it_was_for_tells_nobody()
    {
        (await OfferAsync(Offer("Withdrawn", by: Buyer) with { ListingTitle = null })).Triggers.Should().BeEmpty();
        (await OfferAsync(Offer("Withdrawn", by: Buyer) with { SellerUserId = null })).Triggers.Should().BeEmpty();
        (await ReservationAsync(Reservation(by: Seller) with { ListingTitle = null })).Triggers.Should().BeEmpty();
        (await ReservationAsync(Reservation(by: Buyer) with { SellerUserId = null })).Triggers.Should().BeEmpty();
    }

    // ── The words ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(
        "housing.viewing.cancelled",
        "Viewing cancelled",
        "Your viewing of \"Sunny flat in Quatre Bornes\" on Tue 22 Dec · 13:30, your local time, has been cancelled. "
            + "You do not need to attend.",
        "Your viewing of \"Sunny flat in Quatre Bornes\" on Tue 22 Dec · 13:30 has been cancelled.")]
    [InlineData(
        "housing.viewing.cancelled.by-seeker",
        "Viewing cancelled",
        "A visitor has cancelled their viewing of \"Sunny flat in Quatre Bornes\" on Tue 22 Dec · 13:30, your local time.",
        "A visitor has cancelled their viewing of \"Sunny flat in Quatre Bornes\" on Tue 22 Dec · 13:30.")]
    [InlineData(
        "housing.viewing.request.declined",
        "Viewing request declined",
        "Your request to view \"Sunny flat in Quatre Bornes\" was declined, so no viewing has been arranged.",
        "Your request to view \"Sunny flat in Quatre Bornes\" was declined.")]
    [InlineData(
        "housing.viewing.request.landlord-closed",
        "Your viewing request has ended",
        "The landlord of \"Sunny flat in Quatre Bornes\" has closed their account, so nobody can answer your request to "
            + "view it. It was not a decision about you.",
        "The landlord of \"Sunny flat in Quatre Bornes\" has closed their account.")]
    [InlineData(
        "housing.viewing.request.withdrawn",
        "Viewing request withdrawn",
        "A member has withdrawn their request to view \"Sunny flat in Quatre Bornes\". You do not need to answer it.",
        "A member has withdrawn their request to view \"Sunny flat in Quatre Bornes\".")]
    [InlineData(
        "housing.reservation.withdrawn",
        "Request withdrawn",
        "A member has withdrawn their request for \"Sunny flat in Quatre Bornes\", so you no longer need to hold it for "
            + "them.",
        "A member has withdrawn their request for \"Sunny flat in Quatre Bornes\".")]
    [InlineData(
        "housing.reservation.landlord-closed",
        "Your request has ended",
        "The landlord of \"Sunny flat in Quatre Bornes\" has closed their account, so your request for it has ended. "
            + "It was not a decision about you.",
        "The landlord of \"Sunny flat in Quatre Bornes\" has closed their account.")]
    public void Each_says_what_ended_in_plain_words_and_opens_the_home(
        string key, string title, string body, string shortBody)
    {
        var rendered = Render(key);

        rendered.Title.Should().Be(title);
        rendered.Body.Should().Be(body);
        rendered.ShortBody.Should().Be(shortBody);
        rendered.Route.Should().Be("/housing/8f2c");
    }

    [Theory]
    [InlineData(
        "marketplace.offer.withdrawn",
        "Offer withdrawn",
        "A buyer has withdrawn their offer on \"Toyota Corolla 2018\". You do not need to answer it.",
        "A buyer has withdrawn their offer on \"Toyota Corolla 2018\".")]
    [InlineData(
        "marketplace.offer.item-sold",
        "The item has sold",
        "\"Toyota Corolla 2018\" has sold to somebody else, so your offer on it has ended.",
        "\"Toyota Corolla 2018\" has sold to somebody else.")]
    [InlineData(
        "marketplace.offer.seller-closed",
        "Your offer has ended",
        "The seller of \"Toyota Corolla 2018\" has closed their account, so your offer on it has ended. "
            + "It was not a decision about you.",
        "The seller of \"Toyota Corolla 2018\" has closed their account.")]
    [InlineData(
        "marketplace.reservation.cancelled",
        "Reservation cancelled",
        "The seller has cancelled your reservation of \"Toyota Corolla 2018\", so there is nothing to collect.",
        "Your reservation of \"Toyota Corolla 2018\" has been cancelled.")]
    [InlineData(
        "marketplace.reservation.cancelled.by-buyer",
        "Reservation cancelled",
        "A buyer has cancelled their reservation of \"Toyota Corolla 2018\", so you no longer need to hold it for them.",
        "A buyer has cancelled their reservation of \"Toyota Corolla 2018\".")]
    [InlineData(
        "marketplace.reservation.seller-closed",
        "Your reservation has ended",
        "The seller of \"Toyota Corolla 2018\" has closed their account, so your reservation of it has ended. "
            + "It was not a decision about you.",
        "The seller of \"Toyota Corolla 2018\" has closed their account.")]
    public void Each_says_what_ended_in_plain_words_and_opens_the_listing(
        string key, string title, string body, string shortBody)
    {
        var rendered = Render(key, Corolla);

        rendered.Title.Should().Be(title);
        rendered.Body.Should().Be(body);
        rendered.ShortBody.Should().Be(shortBody);
        rendered.Route.Should().Be("/marketplace/8f2c");
    }

    /// <summary>A rule for an audience no consumer names, or the other way round, is silence that nothing reports.</summary>
    [Fact]
    public async Task Every_one_of_them_has_a_rule_and_the_rule_has_words()
    {
        var sent = new[]
        {
            await ViewingAsync(Viewing(by: Landlord)),
            await ViewingAsync(Viewing(by: Seeker)),
            await ViewingAsync(Viewing(by: Landlord) with { ScheduledFor = null }),
            await ViewingAsync(Viewing(by: Seeker) with { ScheduledFor = null }),
            await ViewingAsync(Viewing(by: null) with { ScheduledFor = null, LandlordClosed = true }),
            await RequestAsync(Request("Cancelled", by: Seeker)),
            await RequestAsync(Request("Declined", by: Landlord)),
            await RequestAsync(Request("Cancelled", by: null) with { LandlordClosed = true }),
            await OfferAsync(Offer("Withdrawn", by: Buyer)),
            await OfferAsync(Offer("Withdrawn", by: Seller) with { ItemSold = true }),
            await OfferAsync(Offer("Withdrawn", by: null) with { SellerClosed = true }),
            await ReservationAsync(Reservation(by: Seller)),
            await ReservationAsync(Reservation(by: Buyer)),
            await ReservationAsync(Reservation(by: null) with { SellerClosed = true }),
        };

        var rules = new CommerceNotificationRuleContributor().GetRules().ToList();
        var templates = new CommerceNotificationTemplateContributor().GetTemplates().Select(template => template.Key).ToList();

        var told = sent.SelectMany(one => one.Triggers)
            .Select(trigger => rules.Should()
                .ContainSingle(rule => rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
                .Which.TemplateKey)
            .ToList();

        told.Should().HaveCount(sent.Length).And.OnlyHaveUniqueItems("each ending has words of its own");
        told.Should().BeSubsetOf(templates);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private static ViewingCompletedIntegrationEvent Viewing(Guid? by) => new()
    {
        ViewingId = Subject,
        ListingId = Guid.NewGuid(),
        LandlordId = Guid.NewGuid(),
        SeekerUserId = Seeker,
        Outcome = "Cancelled",
        WasNoShow = false,
        CompletedAt = Now,
        LandlordUserId = Landlord,
        CancelledBy = by,
        ListingTitle = Flat,
        ScheduledFor = Appointment
    };

    private static Task<RecordingDispatcher> ViewingAsync(ViewingCompletedIntegrationEvent viewing) =>
        HandleAsync(dispatcher => new ViewingCompletedConsumer(dispatcher), viewing);

    private static HousingReservationCancelled Request(string outcome, Guid? by) => new()
    {
        ReservationId = Subject,
        ListingId = Guid.NewGuid(),
        LandlordId = Guid.NewGuid(),
        SeekerUserId = Seeker,
        Units = 1,
        RemainingUnits = 1,
        Outcome = outcome,
        CancelledBy = by,
        CancelledAt = Now,
        LandlordUserId = Landlord,
        ListingTitle = Flat
    };

    private static Task<RecordingDispatcher> RequestAsync(HousingReservationCancelled request) =>
        HandleAsync(dispatcher => new HousingReservationCancelledConsumer(dispatcher), request);

    private static OfferRejectedIntegrationEvent Offer(string status, Guid? by) => new()
    {
        OfferId = Subject,
        ListingId = Guid.NewGuid(),
        SellerId = Guid.NewGuid(),
        BuyerUserId = Buyer,
        Status = status,
        Amount = 7_500m,
        CurrencyCode = "GBP",
        SettledBy = by,
        SettledAt = Now,
        SellerUserId = Seller,
        ListingTitle = Corolla
    };

    private static Task<RecordingDispatcher> OfferAsync(OfferRejectedIntegrationEvent offer) =>
        HandleAsync(dispatcher => new MarketplaceOfferRejectedConsumer(dispatcher), offer);

    private static MarketplaceReservationCancelled Reservation(Guid? by) => new()
    {
        ReservationId = Subject,
        ListingId = Guid.NewGuid(),
        SellerId = Guid.NewGuid(),
        BuyerUserId = Buyer,
        Quantity = 1,
        RemainingQuantity = 1,
        WasExpired = false,
        CancelledBy = by,
        CancelledAt = Now,
        SellerUserId = Seller,
        ListingTitle = Corolla
    };

    private static Task<RecordingDispatcher> ReservationAsync(MarketplaceReservationCancelled reservation) =>
        HandleAsync(dispatcher => new MarketplaceReservationCancelledConsumer(dispatcher), reservation);

    private static void ShouldTell(RecordingDispatcher sent, Guid recipient, string audience)
    {
        var trigger = sent.Triggers.Should().ContainSingle().Subject;

        trigger.RecipientUserId.Value.Should().Be(recipient);
        trigger.Audience.Should().Be(audience);
    }

    private static RenderedTemplate Render(string key, string title = Flat)
    {
        var seed = new CommerceNotificationTemplateContributor().GetTemplates().Single(template => template.Key == key);

        var rendered = new DefaultTemplateRenderer(new DefaultDeepLinkResolver(), new FakeClock(Now)).Render(
            new TemplateRenderRequest
            {
                Template = new NotificationTemplateSeedAssembler(NullLogger<NotificationTemplateSeedAssembler>.Instance)
                    .Build(seed, new FakeGuidGenerator(), Now)!,
                Language = "en",
                TimeZoneId = Mauritius,
                Values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["listingTitle"] = title, ["listingId"] = "8f2c", ["scheduledFor"] = Appointment
                }
            });

        rendered.IsSuccess.Should().BeTrue();

        return rendered.Value;
    }

    /// <summary>Driven through the message-bus entry point, so what a consumer translated and never sent fails here.</summary>
    private static async Task<RecordingDispatcher> HandleAsync<TEvent>(
        Func<INotificationDispatcher, ModuleEventConsumer<TEvent>> build, TEvent integrationEvent)
        where TEvent : IIntegrationEvent
    {
        var dispatcher = new RecordingDispatcher();

        await build(dispatcher).Handle(new IntegrationEventNotification<TEvent>(integrationEvent), CancellationToken.None);

        return dispatcher;
    }

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        public List<NotificationTrigger> Triggers { get; } = [];

        public List<(Guid Recipient, string Module, string SubjectType, string SubjectId)> CalledOff { get; } = [];

        public Task<Result<NotificationDispatchResult>> DispatchAsync(
            NotificationTrigger trigger, CancellationToken cancellationToken = default)
        {
            Triggers.Add(trigger);

            return Task.FromResult(Result.Success(NotificationDispatchResult.Nothing(trigger.RecipientUserId)));
        }

        public Task CallOffAsync(
            UserId recipientUserId,
            string sourceModule,
            string subjectType,
            string subjectId,
            CancellationToken cancellationToken = default)
        {
            CalledOff.Add((recipientUserId.Value, sourceModule, subjectType, subjectId));

            return Task.CompletedTask;
        }
    }
}
