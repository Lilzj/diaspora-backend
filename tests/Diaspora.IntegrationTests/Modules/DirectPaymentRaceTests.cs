using System.Net;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Infrastructure.Ledger;
using Diaspora.Persistence;
using Diaspora.Platform.Services.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Members who pay each other at the same moment, against real Postgres (1 Jan 2027). See
/// <see cref="PostgresRaceTests"/> for why SQLite cannot show this.
/// <para>
/// Each test says what must be true however the two requests fall: the money is where the answers say it is, nobody is
/// told of an error of ours, and whoever came second can send the same request again and get a real answer.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class DirectPaymentRaceTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const int Rounds = 5;

    private const string Direct = "/api/v1/financial/direct-payments";

    private const string Item = "MarketplaceListing";

    private const decimal Price = 7_500m;

    /// <summary>The one refusal after which the app sends a payment again, with the same key.</summary>
    private const string LostRace = "Platform.Resource.ConcurrencyConflict";

    public DirectPaymentRaceTests(PostgresWebApplicationFactory factory) : base(factory)
    {
        factory.EnsureDatabaseCreated();
    }

    [PostgresFact]
    public async Task The_last_one_is_sold_to_one_of_two()
    {
        var seller = await SellerAsync();
        var (one, two) = (await MemberAsync(Price * Rounds), await MemberAsync(Price * Rounds));

        for (var round = 0; round < Rounds; round++)
        {
            var item = await seller.ItemAsync($"Bicycle {round}");

            var answers = await AtOnceAsync(
                again => PayAsync(one, Item, item, Price, again), again => PayAsync(two, Item, item, Price, again));

            answers.Count(answer => answer.IsPaid).Should().Be(1, "there was one (round {0})", round);
            answers.Single(answer => !answer.IsPaid).Code.Should().Be(FinancialErrorCodes.DirectPaymentSubjectOver);
            (await Factory.RupeesAsync(seller.Id)).Should().Be(Price * (round + 1));
        }

        (await Factory.RupeesAsync(one.Id) + await Factory.RupeesAsync(two.Id)).Should().Be(Price * Rounds);
    }

    [PostgresFact]
    public async Task A_home_takes_the_deposit_of_one_of_two()
    {
        var landlord = await MemberAsync(0);
        await landlord.LandlordAsync("Amara");
        var (one, two) = (await MemberAsync(9_000m * Rounds), await MemberAsync(9_000m * Rounds));

        for (var round = 0; round < Rounds; round++)
        {
            var home = await landlord.HomeAsync($"Two rooms {round}", deposit: 9_000m);

            var answers = await AtOnceAsync(
                again => PayAsync(one, "HousingListing", home, 9_000m, again),
                again => PayAsync(two, "HousingListing", home, 9_000m, again));

            answers.Count(answer => answer.IsPaid).Should().Be(1, "it has one place (round {0})", round);
            (await Factory.RupeesAsync(landlord.Id)).Should().Be(9_000m * (round + 1));
        }
    }

    /// <summary>A phone that sends it again before the first answer came.</summary>
    [PostgresFact]
    public async Task One_payment_sent_twice_at_once_is_made_once()
    {
        var seller = await SellerAsync();
        var buyer = await MemberAsync(Price * Rounds * 2);

        for (var round = 0; round < Rounds; round++)
        {
            var item = await seller.ItemAsync($"Bicycle {round}", quantity: 2);
            var key = Guid.NewGuid();

            var answers = await AtOnceAsync(
                _ => PayAsync(buyer, Item, item, Price, key), _ => PayAsync(buyer, Item, item, Price, key));

            answers.Should().OnlyContain(answer => answer.IsPaid, "both are told of the one payment (round {0})", round);
            answers.Select(answer => answer.Payment).Distinct().Should().ContainSingle();
            (await Factory.RupeesAsync(seller.Id)).Should().Be(Price * (round + 1));
        }
    }

    /// <summary>Both payments want to open the wallet of a seller who never had one.</summary>
    [PostgresFact]
    public async Task Two_who_pay_somebody_for_the_first_time_both_pay()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var seller = await SellerAsync();
            var (bicycle, lamp) = (await seller.ItemAsync("Bicycle"), await seller.ItemAsync("Lamp"));
            var (one, two) = (await MemberAsync(Price), await MemberAsync(Price));
            (await WalletsInRupeesAsync(seller.Id)).Should().Be(0, "the first payment opens it");

            var answers = await AtOnceAsync(
                again => PayAsync(one, Item, bicycle, Price, again), again => PayAsync(two, Item, lamp, Price, again));

            answers.Should().OnlyContain(answer => answer.IsPaid, "they pay for two things (round {0})", round);
            (await Factory.RupeesAsync(seller.Id)).Should().Be(Price * 2);
            (await WalletsInRupeesAsync(seller.Id)).Should().Be(1);
        }
    }

    /// <summary>
    /// Two that write the same rows in opposite orders wait for each other, until the database ends one of them. The
    /// other is not done by then, so whoever sends theirs again at once loses a second time. The ids decide on the order.
    /// By chance two of one millisecond come the wrong way round, and here every other request gets them so.
    /// </summary>
    [PostgresFact]
    public async Task Whoever_opens_the_same_wallets_waits_in_one_line()
    {
        var seller = await MemberAsync(0);

        foreach (var currency in new[] { "KES", "NGN", "ZAR" })
        {
            await OneIsWrittenAsync(async (services, ids, token) =>
            {
                var account = await services.GetRequiredService<IFinancialAccountRepository>()
                    .FindByOwnerAsync(seller.Id, FinancialAccountType.Personal, token);

                await ActivatorUtilities.CreateInstance<FinancialIdentityService>(services, ids)
                    .EnsureWalletsAsync(account!, currency, token);
            });
        }
    }

    /// <summary>The same for the entries that a payment leaves in two wallets. Every third goes the other way.</summary>
    [PostgresFact]
    public async Task Whoever_moves_money_between_the_same_wallets_waits_in_one_line()
    {
        var (one, two) = (await MemberAsync(Price), await MemberAsync(Price));
        var wallets = await Factory.ReadAsync(db => db.Set<Wallet>().AsNoTracking()
            .Where(wallet => (wallet.OwnerId == one.Id || wallet.OwnerId == two.Id)
                && wallet.WalletType == WalletType.Primary && wallet.Currency == "MUR")
            .Select(wallet => wallet.Id)
            .ToListAsync());
        var moved = 0;

        for (var round = 0; round < 3; round++)
        {
            await OneIsWrittenAsync(async (services, ids, token) =>
            {
                var (from, to) = Interlocked.Increment(ref moved) % 3 == 0
                    ? (wallets[1], wallets[0])
                    : (wallets[0], wallets[1]);
                var posted = await ActivatorUtilities.CreateInstance<LedgerPostingService>(services, ids).PostAsync(
                    new LedgerPostingRequest
                    {
                        TransactionType = TransactionType.Adjustment,
                        Amount = Money.FromAmount(1, "MUR"),
                        Description = "Money for a test",
                        Audit = AuditStamp.Create(FinancialActor.System("tests"), FinancialSource.System, "A test."),
                        Reference = $"test:{Guid.NewGuid():N}",
                        Legs = [Leg(from, LedgerDirection.Debit), Leg(to, LedgerDirection.Credit)]
                    },
                    token);

                posted.IsSuccess.Should().BeTrue();
            });
        }

        static LedgerPostingLeg Leg(WalletId wallet, LedgerDirection direction) => new()
        {
            WalletId = wallet,
            Direction = direction,
            Amount = Money.FromAmount(1, "MUR"),
            EntryType = LedgerEntryType.Adjustment
        };
    }

    /// <summary>The seller gives it back at the moment staff decide that they must.</summary>
    [PostgresFact]
    public async Task What_the_seller_and_staff_both_give_back_goes_back_once()
    {
        var seller = await SellerAsync();
        var staff = Factory.Person((await SignInAsRoleAsync("Admin")).Auth);

        for (var round = 0; round < Rounds; round++)
        {
            var item = await seller.ItemAsync($"Bicycle {round}");
            var buyer = await MemberAsync(Price);
            var payment = (await ReadAsync(await PayAsync(buyer, Item, item, Price, Guid.NewGuid()))).Payment;
            var request = (await DataAsync(await buyer.PostAsync(
                $"/api/v1/financial/payment-intents/{payment}/refund-requests",
                new { reason = "NotDelivered", note = "Nobody was at the door." }))).GetProperty("refundRequestId").GetGuid();
            await Factory.MoveIntoWalletAsync(seller.Id, Price);

            var answers = await Task.WhenAll(
                seller.PostAsync($"{Direct}/{payment}/give-back", new { idempotencyKey = Guid.NewGuid() }),
                staff.PostAsync(
                    $"/api/v1/financial/operations/refund-requests/{request}/decide",
                    new { approve = true, decisionNote = "It never came." }));

            answers.Should().OnlyContain(
                answer => answer.StatusCode == HttpStatusCode.OK || answer.StatusCode == HttpStatusCode.Conflict,
                "a lost race is a refusal, never an error of ours (round {0})", round);
            answers.Should().Contain(answer => answer.StatusCode == HttpStatusCode.OK);

            (await Factory.RupeesAsync(buyer.Id)).Should().Be(Price, "it went back once (round {0})", round);
            (await Factory.RupeesAsync(seller.Id)).Should().Be(Price * (round + 1));
        }
    }

    /// <summary>An owner who presses it on two phones takes out what is there, and not twice that.</summary>
    [PostgresFact]
    public async Task What_an_organisation_has_is_taken_out_once()
    {
        var owner = await MemberAsync(0);
        var organization = await owner.PublishOrganisationAsync("Supper club");

        for (var round = 0; round < Rounds; round++)
        {
            await Factory.MoveIntoWalletAsync(organization, Price, FinancialAccountType.Organization);

            var answers = await AtOnceAsync(
                again => TakeOutAsync(owner, organization, again), again => TakeOutAsync(owner, organization, again));

            answers.Count(answer => answer.IsPaid).Should().Be(1, "there was so much (round {0})", round);
            answers.Single(answer => !answer.IsPaid).Code.Should().Be(FinancialErrorCodes.InsufficientFunds);
            (await Factory.RupeesAsync(organization)).Should().Be(0m);
            (await Factory.RupeesAsync(owner.Id)).Should().Be(Price * (round + 1));
        }
    }

    [PostgresFact]
    public async Task One_taking_out_sent_twice_at_once_is_made_once()
    {
        var owner = await MemberAsync(0);
        var organization = await owner.PublishOrganisationAsync("Supper club");

        for (var round = 0; round < Rounds; round++)
        {
            await Factory.MoveIntoWalletAsync(organization, Price * 2, FinancialAccountType.Organization);
            var key = Guid.NewGuid();

            var answers = await AtOnceAsync(
                _ => TakeOutAsync(owner, organization, key), _ => TakeOutAsync(owner, organization, key));

            answers.Should().OnlyContain(answer => answer.IsPaid, "both are told of the one (round {0})", round);
            answers.Select(answer => answer.Payment).Distinct().Should().ContainSingle();
            (await Factory.RupeesAsync(organization)).Should().Be(Price * (round + 1));
            (await Factory.RupeesAsync(owner.Id)).Should().Be(Price * (round + 1));
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private static Task<HttpResponseMessage> TakeOutAsync(ListingPerson owner, Guid organization, Guid key) =>
        owner.PostAsync(
            $"/api/v1/financial/organizations/{organization}/wallet/take-out",
            new { amount = Price, currency = "MUR", idempotencyKey = key });

    private sealed record Answer(HttpStatusCode Status, string? Code, Guid? Payment)
    {
        public bool IsPaid => Status == HttpStatusCode.OK;
    }

    /// <summary>Sends both at once. What is refused only because the other was quicker is sent again, as the app does.</summary>
    /// <summary>
    /// Lets several requests write the same rows, all from the same moment. One of them is written, and every other
    /// finds that out from the row that is there. None is ended by the database.
    /// </summary>
    private async Task OneIsWrittenAsync(Func<IServiceProvider, IGuidGenerator, CancellationToken, Task> write)
    {
        const int Many = 6;

        using var scope = Factory.Services.CreateScope();
        var door = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        // Nobody writes to these tables until all of them stand at the door.
        var all = await door.ExecuteTransactionalAsync(
            async token =>
            {
                await door.Database.ExecuteSqlAsync(
                    $"LOCK TABLE financial.financial_wallets, financial.financial_ledger_entries IN SHARE MODE", token);

                var requests = Task.WhenAll(Enumerable.Range(0, Many).Select(turn => WriteAsync(turn % 2 == 1)));
                var patience = DateTimeOffset.UtcNow.AddSeconds(30);

                while (await door.Database.SqlQuery<int>(
                    $"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE NOT granted").SingleAsync(token) < Many)
                {
                    DateTimeOffset.UtcNow.Should().BeBefore(patience, "all of them come to the door");
                    await Task.Delay(50, token);
                }

                return requests;
            });

        var outcomes = await all;

        outcomes.Should().ContainSingle(outcome => outcome == null);
        outcomes.Where(outcome => outcome is not null).Should().AllBeOfType<DuplicateRecordException>();

        async Task<Exception?> WriteAsync(bool backwards)
        {
            using var own = Factory.Services.CreateScope();
            var context = own.ServiceProvider.GetRequiredService<DiasporaDbContext>();

            return await Record.ExceptionAsync(() => context.ExecuteTransactionalAsync(async token =>
            {
                await write(own.ServiceProvider, new Ids(backwards), token);

                return await context.SaveChangesAsync(token);
            }));
        }
    }

    /// <summary>Each id is higher than the one before it, or each is lower.</summary>
    private sealed class Ids(bool backwards) : IGuidGenerator
    {
        private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;
        private int _made;

        public Guid NewGuid() => Guid.NewGuid();

        public Guid NewSequentialGuid()
        {
            _made++;

            return Guid.CreateVersion7(_start.AddSeconds(backwards ? -_made : _made));
        }
    }

    private static async Task<Answer[]> AtOnceAsync(params Func<Guid, Task<HttpResponseMessage>>[] requests)
    {
        return await Task.WhenAll(requests.Select(async send =>
        {
            var key = Guid.NewGuid();
            var answer = await ReadAsync(await send(key));

            if (answer.Code == LostRace)
            {
                answer = await ReadAsync(await send(key));
            }

            answer.Status.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);

            return answer;
        }));
    }

    private static async Task<Answer> ReadAsync(HttpResponseMessage response)
    {
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        return response.IsSuccessStatusCode
            ? new Answer(response.StatusCode, null, MadeBy(body.GetProperty("data")))
            : new Answer(response.StatusCode, body.TryGetProperty("code", out var code) ? code.GetString() : null, null);
    }

    /// <summary>The payment that was made, or the transaction when it was no payment.</summary>
    private static Guid MadeBy(JsonElement made) =>
        (made.TryGetProperty("transactionId", out var transaction) ? transaction : made.GetProperty("paymentIntentId")).GetGuid();

    private static Task<HttpResponseMessage> PayAsync(
        ListingPerson buyer, string subjectType, Guid subjectId, decimal amount, Guid key) =>
        buyer.PostAsync(
            Direct, new { subjectType, subjectId, amount, currency = "MUR", idempotencyKey = key.ToString("N") });

    private async Task<ListingPerson> SellerAsync()
    {
        var seller = await MemberAsync(0);
        await seller.SellerAsync("Amara");

        return seller;
    }

    private async Task<ListingPerson> MemberAsync(decimal rupees)
    {
        // Not the suite's counter. See PostgresRaceTests.
        var (_, auth) = await RegisterVerifiedMemberAsync($"+23480{Random.Shared.Next(10_000_000, 100_000_000)}");
        await Factory.DrainOutboxAsync();

        using (var scope = Factory.Services.CreateScope())
        {
            var identities = scope.ServiceProvider.GetRequiredService<FinancialIdentityService>();

            await identities.ActivateAsync(
                await identities.GetOrCreateAsync(auth.User.Id, FinancialAccountType.Personal, "USD"));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        if (rupees > 0)
        {
            await Factory.MoveIntoWalletAsync(auth.User.Id, rupees);
        }

        return Factory.Person(auth);
    }

    private Task<int> WalletsInRupeesAsync(Guid owner) =>
        Factory.ReadAsync(db => db.Set<Wallet>().AsNoTracking()
            .CountAsync(wallet => wallet.OwnerId == owner
                && wallet.WalletType == WalletType.Primary && wallet.Currency == "MUR"));
}
