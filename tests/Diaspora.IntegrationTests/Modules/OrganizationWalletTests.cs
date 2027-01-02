using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Application.Consumers.Appeals;
using Diaspora.Modules.Financial.Application.Privacy;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.EventSeriesTestDriver;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What an organization is paid, over HTTP (owner, 1 Jan 2027): the people who run it see it and can give it back, and only
/// an owner takes it out.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class OrganizationWalletTests : DirectPaymentTestBase
{
    private const string Event = "Event";

    private const decimal Entry = 500m;

    private const string Organizations = "/api/v1/community-life/organizations";

    public OrganizationWalletTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── Paid into ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_organisations_event_is_paid_to_the_organisation()
    {
        var club = await ClubAsync();
        var guest = await GoingAsync(club);

        var quote = await guest.GetAsync($"{Direct}/quote?subjectType={Event}&subjectId={club.Supper}");
        quote.GetProperty("canPay").GetBoolean().Should().BeTrue();
        quote.GetProperty("payeeOrganizationId").GetGuid().Should().Be(club.Id);
        Text(quote, "payeeUserId").Should().BeNull("whoever made the event gets nothing");

        await PaidForAsync(guest, Event, club.Supper, Entry);

        (await Factory.RupeesAsync(club.Id)).Should().Be(Entry);
        (await BalanceAsync(club.Owner)).Should().Be(0m);
        (await BalanceAsync(guest)).Should().Be(0m);

        foreach (var person in new[] { club.Owner, club.Administrator })
        {
            (await HeardAsync(person)).Should().ContainSingle().Which.Should().Contain("was paid");
        }

        (await HeardAsync(club.Member)).Should().BeEmpty();
    }

    /// <summary>It is not theirs, so they have somebody to pay.</summary>
    [Fact]
    public async Task Somebody_who_runs_it_pays_like_everybody_else()
    {
        var club = await ClubAsync();
        await FillWalletAsync(club.Owner, Entry);
        await club.Owner.AnswerAsync(club.Supper);

        await PaidForAsync(club.Owner, Event, club.Supper, Entry);

        (await Factory.RupeesAsync(club.Id)).Should().Be(Entry);
        (await HeardAsync(club.Administrator)).Should().ContainSingle();
    }

    /// <summary>The people who run it still see an event that staff have hidden, and nobody is paid for it until it is back.</summary>
    [Fact]
    public async Task An_event_that_staff_have_hidden_is_not_paid_for()
    {
        var club = await ClubAsync();
        await FillWalletAsync(club.Administrator, Entry);
        await club.Administrator.AnswerAsync(club.Supper);
        var supper = CommunityEventId.From(club.Supper);
        await Factory.ReadAsync(db => db.Set<CommunityEvent>().Where(row => row.Id == supper).ExecuteUpdateAsync(
            row => row.SetProperty(found => found.ModerationState, CommunityLifeModerationState.Hidden)));

        await ShouldBeRefusedAsync(
            await PayForAsync(club.Administrator, Event, club.Supper, Entry),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentNotNow);
        (await BalanceAsync(club.Administrator)).Should().Be(Entry);
    }

    [Fact]
    public async Task Nobody_pays_an_organisation_that_is_suspended_and_its_money_stays()
    {
        var club = await ClubAsync();
        var payment = await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);
        var late = await GoingAsync(club);
        await MoveAsync(club.Id, OrganizationStatus.Suspended);

        (await PayForAsync(late, Event, club.Supper, Entry)).IsSuccessStatusCode.Should().BeFalse();
        (await BalanceAsync(late)).Should().Be(Entry);

        var wallet = await WalletAsync(club.Owner, club.Id);
        wallet.GetProperty("canTakeOut").GetBoolean().Should().BeFalse();
        Text(wallet, "refusalMessage").Should().Contain("suspended");
        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, club.Id, Entry),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.OrganizationWalletSuspended);

        // What somebody paid can still go back to them.
        await DataAsync(await GiveBackAsync(club.Owner, payment));
        (await Factory.RupeesAsync(club.Id)).Should().Be(0m);
    }

    [Fact]
    public async Task What_an_organisation_had_when_it_closed_can_still_be_taken_out()
    {
        var club = await ClubAsync();
        await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);
        await MoveAsync(club.Id, OrganizationStatus.Archived);

        await DataAsync(await TakeOutAsync(club.Owner, club.Id, Entry));

        (await BalanceAsync(club.Owner)).Should().Be(Entry);
    }

    // ── Who sees it ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_people_who_run_it_see_what_it_has_and_nobody_else_does()
    {
        var club = await ClubAsync();
        var organizer = await BuyerAsync();
        await JoinAsync(club.Owner, organizer, club.Id, "Organizer");
        var guest = await GoingAsync(club);
        var payment = await PaidForAsync(guest, Event, club.Supper, Entry);

        foreach (var (person, canTakeOut) in new[] { (club.Owner, true), (club.Administrator, false) })
        {
            var wallet = await WalletAsync(person, club.Id);
            wallet.GetProperty("canTakeOut").GetBoolean().Should().Be(canTakeOut);
            (Text(wallet, "refusalMessage") is null).Should().Be(canTakeOut);
            Rupees(wallet.GetProperty("wallets").EnumerateArray().Single().GetProperty("available")).Should().Be(Entry);

            var change = (await ChangesAsync(person, club.Id)).Should().ContainSingle().Subject;
            change.GetProperty("by").GetProperty("userId").GetGuid().Should().Be(guest.Id);
            change.GetProperty("transaction").GetProperty("direction").GetString().Should().Be("Credit");
            change.GetProperty("transaction").GetProperty("paymentIntentId").GetGuid().Should().Be(payment);

            (await person.GetAsync($"{Direct}/{payment}")).GetProperty("otherParty").GetProperty("userId").GetGuid()
                .Should().Be(guest.Id);
        }

        foreach (var person in new[] { organizer, club.Member, guest, await BuyerAsync(), await StaffAsync("Admin") })
        {
            await HiddenAsync(await person.Client.GetAsync(At(club.Id)));
            await HiddenAsync(await person.Client.GetAsync($"{At(club.Id)}/transactions"));
            await HiddenAsync(await TakeOutAsync(person, club.Id, Entry));
        }

        // Whoever paid reads whom they paid.
        var theirs = (await guest.GetAsync($"{Direct}/{payment}")).GetProperty("otherParty");
        theirs.GetProperty("organizationId").GetGuid().Should().Be(club.Id);
        theirs.GetProperty("name").GetString().Should().Be(await NameAsync(club));
        Text(theirs, "userId").Should().BeNull();
        (await organizer.Client.GetAsync($"{Direct}/{payment}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task One_that_nobody_has_paid_has_nothing_to_show()
    {
        var club = await ClubAsync();
        await PaidAsync();

        (await WalletAsync(club.Owner, club.Id)).GetProperty("wallets").EnumerateArray().Should().BeEmpty();
        (await ChangesAsync(club.Owner, club.Id)).Should().BeEmpty("what others did with their money is not its");
        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, club.Id, 1m), HttpStatusCode.Conflict, FinancialErrorCodes.InsufficientFunds);
    }

    // ── Taking it out ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_owner_takes_money_out_and_the_others_hear_of_it()
    {
        var club = await ClubAsync();
        await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);
        await HeardAsync(club.Administrator);

        var moved = await DataAsync(await TakeOutAsync(club.Owner, club.Id, 200m));
        moved.GetProperty("description").GetString().Should().Be($"From the wallet of {await NameAsync(club)}");

        (await Factory.RupeesAsync(club.Id)).Should().Be(300m);
        (await BalanceAsync(club.Owner)).Should().Be(200m);
        (await HeardAsync(club.Administrator)).Should().HaveCount(2)
            .And.Contain(title => title.Contains("was taken out", StringComparison.Ordinal));
        (await HeardAsync(club.Owner)).Should().ContainSingle("they know that they did it");

        // Both of them read who it was.
        foreach (var person in new[] { club.Owner, club.Administrator })
        {
            var change = (await ChangesAsync(person, club.Id))[0];
            change.GetProperty("by").GetProperty("userId").GetGuid().Should().Be(club.Owner.Id);
            change.GetProperty("transaction").GetProperty("direction").GetString().Should().Be("Debit");
        }

        // And it is in the owner's own history, as money that came in.
        var own = (await club.Owner.GetAsync($"{Financial}/wallets/me/transactions")).EnumerateArray()
            .Single(row => row.GetProperty("transactionId").GetGuid() == moved.GetProperty("transactionId").GetGuid());
        own.GetProperty("direction").GetString().Should().Be("Credit");
    }

    [Fact]
    public async Task Only_an_owner_takes_it_out_and_no_more_than_there_is()
    {
        var club = await ClubAsync();
        await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);

        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Administrator, club.Id, 100m),
            HttpStatusCode.Forbidden,
            FinancialErrorCodes.OrganizationWalletOwnerOnly);
        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, club.Id, Entry + 1m), HttpStatusCode.Conflict, FinancialErrorCodes.InsufficientFunds);
        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, club.Id, 1m, currency: "GBP"),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.InsufficientFunds);
        (await TakeOutAsync(club.Owner, club.Id, 0m)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await TakeOutAsync(club.Owner, club.Id, -5m)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Factory.RupeesAsync(club.Id)).Should().Be(Entry);
        (await BalanceAsync(club.Administrator)).Should().Be(0m);
        (await BalanceAsync(club.Owner)).Should().Be(0m);
    }

    [Fact]
    public async Task Sent_twice_it_is_taken_out_once()
    {
        var club = await ClubAsync();
        var other = await ClubAsync(club.Owner);
        await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);
        await PaidForAsync(await GoingAsync(other), Event, other.Supper, Entry);
        var key = Guid.NewGuid();

        var first = await DataAsync(await TakeOutAsync(club.Owner, club.Id, 200m, key));
        var second = await DataAsync(await TakeOutAsync(club.Owner, club.Id, 200m, key));

        second.GetProperty("transactionId").GetGuid().Should().Be(first.GetProperty("transactionId").GetGuid());
        (await Factory.RupeesAsync(club.Id)).Should().Be(300m);

        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, other.Id, 200m, key),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.OrganizationWalletKeyReused);
        (await Factory.RupeesAsync(other.Id)).Should().Be(Entry);

        // And it says nothing of what was taken out to somebody else who sends it.
        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Administrator, club.Id, 200m, key),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.OrganizationWalletKeyReused);
    }

    [Fact]
    public async Task An_owner_whose_money_staff_have_restricted_takes_nothing_out()
    {
        var club = await ClubAsync();
        await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);
        await FillWalletAsync(club.Owner, 1m);
        await Factory.ChangeAsync(async db =>
            (await db.Set<FinancialAccount>().SingleAsync(account =>
                account.OwnerId == club.Owner.Id && account.AccountType == FinancialAccountType.Personal))
            .Restrict("Somebody looks into it.", DateTimeOffset.UtcNow));

        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, club.Id, 200m), HttpStatusCode.Conflict, FinancialErrorCodes.AccountRestricted);

        (await Factory.RupeesAsync(club.Id)).Should().Be(Entry);
        (await BalanceAsync(club.Owner)).Should().Be(1m);
    }

    // ── Giving it back ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Anybody_who_runs_it_gives_a_payment_back()
    {
        var club = await ClubAsync();
        var guest = await GoingAsync(club);
        var payment = await PaidForAsync(guest, Event, club.Supper, Entry);

        await HiddenAsync(await GiveBackAsync(club.Member, payment));
        await DataAsync(await GiveBackAsync(club.Administrator, payment));

        (await BalanceAsync(guest)).Should().Be(Entry);
        (await Factory.RupeesAsync(club.Id)).Should().Be(0m);
        (await HeardAsync(club.Owner)).Should().HaveCount(2)
            .And.Contain(title => title.Contains(" back", StringComparison.Ordinal));
        (await HeardAsync(club.Administrator)).Should().ContainSingle("they know that they gave it back");

        // The one that went back does not say who did it: staff can have.
        var back = (await ChangesAsync(club.Owner, club.Id))[0];
        back.GetProperty("transaction").GetProperty("direction").GetString().Should().Be("Debit");
        back.TryGetProperty("by", out var by).Should().BeTrue();
        by.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task An_administrator_does_not_give_back_what_they_paid_themselves()
    {
        var club = await ClubAsync();
        await FillWalletAsync(club.Administrator, Entry);
        await club.Administrator.AnswerAsync(club.Supper);
        var payment = await PaidForAsync(club.Administrator, Event, club.Supper, Entry);

        await ShouldBeRefusedAsync(
            await GiveBackAsync(club.Administrator, payment), HttpStatusCode.Forbidden, FinancialErrorCodes.RefundOfOwnPayment);
        (await Factory.RupeesAsync(club.Id)).Should().Be(Entry);

        await DataAsync(await GiveBackAsync(club.Owner, payment));
        (await BalanceAsync(club.Administrator)).Should().Be(Entry);
    }

    [Fact]
    public async Task What_was_taken_out_cannot_be_given_back()
    {
        var club = await ClubAsync();
        var payment = await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);
        await DataAsync(await TakeOutAsync(club.Owner, club.Id, Entry));

        var refused = await GiveBackAsync(club.Administrator, payment);

        (await refused.Content.ReadAsStringAsync()).Should().Contain("left in the organisation");
        await ShouldBeRefusedAsync(refused, HttpStatusCode.Conflict, FinancialErrorCodes.InsufficientFunds);
        (await BalanceAsync(club.Owner)).Should().Be(Entry);
    }

    [Fact]
    public async Task A_request_reaches_everybody_who_runs_it_and_staff_among_them_do_not_decide()
    {
        var club = await ClubAsync();
        var staff = await StaffAsync("Admin");
        await JoinAsync(club.Owner, staff, club.Id, "Administrator");
        var guest = await GoingAsync(club);
        var payment = await PaidForAsync(guest, Event, club.Supper, Entry);

        var request = (await DataAsync(await guest.PostAsync(
                $"{Financial}/payment-intents/{payment}/refund-requests",
                new { reason = "NotDelivered", note = "Nobody was at the door." })))
            .GetProperty("refundRequestId").GetGuid();

        foreach (var person in new[] { club.Owner, club.Administrator, staff })
        {
            (await HeardAsync(person)).Should().Contain(title => title.StartsWith("Somebody asks", StringComparison.Ordinal));
        }

        await ShouldBeRefusedAsync(
            await DecideAsync(staff, request, approve: true), HttpStatusCode.Forbidden, FinancialErrorCodes.RefundOfOwnPayment);
        await ShouldBeRefusedAsync(
            await staff.PostAsync($"{Financial}/payment-intents/{payment}/refunds", new { reason = "Goodwill" }),
            HttpStatusCode.Forbidden,
            FinancialErrorCodes.RefundOfOwnPayment);

        await DataAsync(await DecideAsync(await StaffAsync("Admin"), request, approve: false));
        (await HeardAsync(club.Administrator)).Should().Contain(title => title.Contains("was turned down", StringComparison.Ordinal));
        (await Factory.RupeesAsync(club.Id)).Should().Be(Entry);
    }

    [Fact]
    public async Task What_staff_had_given_back_is_told_as_that()
    {
        var club = await ClubAsync();
        var guest = await GoingAsync(club);
        var payment = await PaidForAsync(guest, Event, club.Supper, Entry);

        await DataAsync(await (await StaffAsync("Admin")).PostAsync(
            $"{Financial}/payment-intents/{payment}/refunds", new { reason = "NotDelivered" }));

        (await BalanceAsync(guest)).Should().Be(Entry);
        (await HeardAsync(club.Owner)).Should().Contain(
            title => title.StartsWith("Diaspora had ", StringComparison.Ordinal));
    }

    /// <summary>Nobody can open a deleted organisation, so nobody could answer or take anything out afterwards.</summary>
    [Fact]
    public async Task It_is_not_deleted_while_somebody_asks_for_money_back_or_any_is_left()
    {
        var club = await ClubAsync();
        var guest = await GoingAsync(club);
        var payment = await PaidForAsync(guest, Event, club.Supper, Entry);

        await ShouldBeUnsettledAsync("Your organisation’s MUR wallet holds 500.00 MUR. Take it out first.");

        await DataAsync(await guest.PostAsync(
            $"{Financial}/payment-intents/{payment}/refund-requests",
            new { reason = "NotDelivered", note = "Nobody was at the door." }));
        await ShouldBeUnsettledAsync(
            "Somebody who paid your organisation asks for 500.00 MUR back. Give it back, or wait until Diaspora has decided.");

        await DataAsync(await GiveBackAsync(club.Owner, payment));
        var deleted = await club.Owner.Client.DeleteAsync($"{Organizations}/{club.Id}");
        deleted.IsSuccessStatusCode.Should().BeTrue(await deleted.Content.ReadAsStringAsync());

        async Task ShouldBeUnsettledAsync(string why)
        {
            var refused = await club.Owner.Client.DeleteAsync($"{Organizations}/{club.Id}");
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString().Should().Be(why);
        }
    }

    // ── When staff freeze it, and when the last person goes ─────────────────────────────────────

    [Fact]
    public async Task A_frozen_wallet_keeps_its_money_until_an_appeal_is_upheld()
    {
        var club = await ClubAsync();
        await PaidForAsync(await GoingAsync(club), Event, club.Supper, Entry);
        var late = await GoingAsync(club);
        var wallet = (await WalletAsync(club.Owner, club.Id)).GetProperty("wallets")[0].GetProperty("walletId").GetGuid();

        (await (await StaffAsync("Admin")).Client.PutAsJsonAsync(
                $"{Financial}/wallets/{wallet}/status", new { status = "Frozen", reason = "Two payments were reported to us." }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, club.Id, 100m), HttpStatusCode.Conflict, FinancialErrorCodes.WalletFrozen);
        await ShouldBeRefusedAsync(
            await PayForAsync(late, Event, club.Supper, Entry),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentPayeeUnavailable);

        foreach (var person in new[] { club.Owner, club.Administrator })
        {
            await HeardAsync(person);
            (await Factory.NoticesAsync(person.Id)).Should().Contain(notice =>
                notice.Title.EndsWith(" is frozen", StringComparison.Ordinal)
                && notice.Body.Contains("Two payments were reported to us", StringComparison.Ordinal)
                && notice.Route == $"/community-life/org/wallet/{club.Id}");
        }

        // Somebody who does not run it has nothing to appeal about here.
        await AppealUpheldAsync(club.Member, wallet);
        await ShouldBeRefusedAsync(
            await TakeOutAsync(club.Owner, club.Id, 100m), HttpStatusCode.Conflict, FinancialErrorCodes.WalletFrozen);

        await AppealUpheldAsync(club.Administrator, wallet);
        await DataAsync(await TakeOutAsync(club.Owner, club.Id, 100m));
        (await HeardAsync(club.Owner)).Should().Contain(title => title.EndsWith(" is open again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Whoever_runs_it_alone_takes_the_money_out_before_their_account_goes()
    {
        var owner = await BuyerAsync();
        var body = await owner.PublishOrganisationAsync("Supper club");
        var club = new Club(body, owner, owner, owner, await SupperAsync(owner, body));
        var guest = await GoingAsync(club);
        var payment = await PaidForAsync(guest, Event, club.Supper, Entry);
        await DataAsync(await guest.PostAsync(
            $"{Financial}/payment-intents/{payment}/refund-requests", new { reason = "NotDelivered", note = "It was called off." }));

        (await InTheWayAsync(owner)).Should().Contain(text =>
                text.Contains("organisation’s MUR wallet holds 500.00 MUR", StringComparison.Ordinal))
            .And.Contain(text => text.Contains("paid your organisation asks for 500.00 MUR back", StringComparison.Ordinal));

        await DataAsync(await GiveBackAsync(owner, payment));
        (await InTheWayAsync(owner)).Should().BeEmpty();
    }

    // ── What the tests are made of ──────────────────────────────────────────────────────────────

    /// <summary>An organisation with an owner, an administrator and a member, and an event that costs something.</summary>
    private sealed record Club(
        Guid Id, ListingPerson Owner, ListingPerson Administrator, ListingPerson Member, Guid Supper);

    private async Task<Club> ClubAsync(ListingPerson? owner = null)
    {
        owner ??= await BuyerAsync();
        var (administrator, member) = (await BuyerAsync(), await BuyerAsync());
        var body = await owner.PublishOrganisationAsync("Supper club");
        await JoinAsync(owner, administrator, body, "Administrator");
        await JoinAsync(owner, member, body, "Member");

        return new Club(body, owner, administrator, member, await SupperAsync(owner, body));
    }

    private static async Task JoinAsync(ListingPerson owner, ListingPerson colleague, Guid organization, string role)
    {
        var members = $"{Organizations}/{organization}/members";
        var membership = await owner.MakeAsync(
            $"{members}/invitations", new { memberUserId = colleague.Id, role }, "membershipId");

        await colleague.SendAsync($"{members}/{membership}/decision", new { approve = true });
    }

    private static async Task<Guid> SupperAsync(ListingPerson organiser, Guid organization)
    {
        var starts = DateTimeOffset.UtcNow.AddDays(14);
        var supper = (await DataAsync(await organiser.PostAsync(Events, new
        {
            title = $"Supper {Guid.NewGuid():N}",
            summary = "An evening for everybody.",
            categoryKey = "community-meeting",
            startsAt = starts,
            endsAt = starts.AddHours(3),
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            requiresRsvp = true,
            isFree = false,
            entryPrice = Entry,
            entryCurrency = "MUR",
            organizationId = organization
        }))).GetProperty("eventId").GetGuid();

        await DataAsync(await organiser.PostAsync($"{Events}/{supper}/publish", new { }));

        return supper;
    }

    /// <summary>Somebody who has a place at the event, and the price of it.</summary>
    private async Task<ListingPerson> GoingAsync(Club club)
    {
        var guest = await WithMoneyAsync(Entry);
        await guest.AnswerAsync(club.Supper);

        return guest;
    }

    private static string At(Guid organization) => $"{Financial}/organizations/{organization}/wallet";

    private static Task<JsonElement> WalletAsync(ListingPerson person, Guid organization) => person.GetAsync(At(organization));

    private static async Task<List<JsonElement>> ChangesAsync(ListingPerson person, Guid organization) =>
        [.. (await person.GetAsync($"{At(organization)}/transactions")).EnumerateArray()];

    private static Task<HttpResponseMessage> TakeOutAsync(
        ListingPerson person, Guid organization, decimal amount, Guid? key = null, string currency = "MUR") =>
        person.PostAsync(
            $"{At(organization)}/take-out", new { amount, currency, idempotencyKey = key ?? Guid.NewGuid() });

    private static Task<HttpResponseMessage> DecideAsync(ListingPerson staff, Guid request, bool approve) =>
        staff.PostAsync(
            $"{Financial}/operations/refund-requests/{request}/decide",
            new { approve, decisionNote = "We looked at what both of you told us." });

    private static async Task HiddenAsync(HttpResponseMessage response) =>
        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());

    private async Task<string> NameAsync(Club club) =>
        await Factory.ReadAsync(async db =>
            (await db.Set<Organization>().AsNoTracking().SingleAsync(row => row.Id == OrganizationId.From(club.Id))).Name.Value);

    private Task MoveAsync(Guid organization, OrganizationStatus status) =>
        Factory.ChangeAsync(async db =>
            (await db.Set<Organization>().SingleAsync(row => row.Id == OrganizationId.From(organization)))
            .MoveTo(status, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

    private async Task AppealUpheldAsync(ListingPerson person, Guid wallet)
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(
            new IntegrationEventNotification<AppealApprovedIntegrationEvent>(new AppealApprovedIntegrationEvent
            {
                AppealId = Guid.NewGuid(),
                UserId = person.Id,
                AppealType = FinancialAppealApprovedConsumer.MoneyAppealType,
                TargetId = wallet.ToString(),
                DecidedByUserId = Guid.NewGuid(),
                Explanation = "The two payments were real.",
                DecidedAt = DateTimeOffset.UtcNow
            }));
    }

    private async Task<IReadOnlyList<string>> InTheWayAsync(ListingPerson person)
    {
        using var scope = Factory.Services.CreateScope();

        return
        [
            .. (await ActivatorUtilities.CreateInstance<FinancialDeletionBlockers>(scope.ServiceProvider).FindAsync(person.Id))
                .Select(blocker => blocker.Description)
        ];
    }
}
