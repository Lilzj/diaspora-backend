using System.Net;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.IntegrationTests.Common;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// What a deleted account leaves behind, from the first erasure to the last delete a year later, on PostgreSQL
/// (23 Dec 2026). Identity's own erasure needs a sequence that SQLite does not have, so only here does it write what
/// keeps a suspended member out, and only here is the whole way the platform's. Skipped unless
/// <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ErasureFollowUpPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    public ErasureFollowUpPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task What_a_suspended_member_leaves_behind_goes_a_year_later_and_until_then_they_do_not_come_back()
    {
        var (phone, member) = await MemberAsync();
        var words = PublishedThingsTestDriver.UniqueWords();
        var guide = await member.PublishGuideAsync(words);
        var review = await Factory.OpenReviewAsync(ModerationContentTypes.Guide, guide, member.Id);
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetServices<IModerationTarget>()
                .Single(target => target.ContentType == ModerationContentTypes.Guide)
                .ApplyAsync(guide, ModerationOutcome.HidePendingReview, new ModerationActor(
                    Guid.NewGuid(), review, ModerationReasonCode.FraudOrScam, "Somebody is looking at it."));
            await scope.ServiceProvider.GetRequiredService<Domain.Abstractions.IUnitOfWork>().SaveChangesAsync();
        }

        await Factory.DrainOutboxAsync();
        await Factory.KeepOneOfEverythingAsync(member.Id);
        await ChangeAsync(member, user => user.Suspend("Scams.", null, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await EraseAsync(member);

        // The account is nobody's, and everything a receipt promised to keep is there.
        var account = await AccountAsync(member);
        account.IsAnonymized.Should().BeTrue();
        var (kept, books) = (
            await Factory.KeptForComplaintsAsync(member.Id), await Factory.StatementAsync(member.Id));
        kept.Should().OnlyContain(row => row.Value > 0);
        books.Should().NotBeEmpty();
        (await ErasuresAsync(member)).Should().Be(1);
        (await Factory.TablesHoldingAsync(words, "guides")).Should().NotBeEmpty();
        (await FollowUpsAsync(member)).Should().Equal(ErasureFollowUpKind.Review, ErasureFollowUpKind.Complaints);

        // Neither the address nor the number opens an account, in whatever spelling. Two codes are all there is of them.
        var today = BannedContact.DayOf(DateTimeOffset.UtcNow);
        (await CodesAsync(phone)).Should().Equal(
            (BannedContactKind.Email, today.AddDays(365)), (BannedContactKind.Phone, today.AddDays(365)));
        (await SignUpAsync(NextPhoneNumber(), EmailFor(phone).ToUpperInvariant())).Should().Be(HttpStatusCode.Forbidden);
        (await SignUpAsync($"{phone[..4]} {phone[4..8]}-{phone[8..]}", $"new{words}@diaspora.test"))
            .Should().Be(HttpStatusCode.Forbidden);

        // The day after staff have decided about the guide.
        await Factory.EndReviewAsync(review);
        await TimeIsUpAsync(member, ErasureFollowUpKind.Review);
        await PassAsync();

        (await Factory.TablesHoldingAsync(words, "guides")).Should().BeEmpty();
        (await FollowUpsAsync(member)).Should().Equal(ErasureFollowUpKind.Complaints);
        (await ErasuresAsync(member)).Should().Be(1, "it was erased once, whoever goes through it afterwards");
        (await CodesAsync(phone)).Should().HaveCount(2);

        // A year later.
        await TimeIsUpAsync(member, ErasureFollowUpKind.Complaints);
        await Factory.ReadAsync(db => db.Set<BannedContact>()
            .ExecuteUpdateAsync(set => set.SetProperty(contact => contact.EndsOn, today)));
        await PassAsync();

        (await Factory.KeptForComplaintsAsync(member.Id)).Should().OnlyContain(row => row.Value == 0);
        (await Factory.StatementAsync(member.Id)).Should().Equal(books, "money records are kept for seven years");
        (await FollowUpsAsync(member)).Should().BeEmpty();
        (await CodesAsync(phone)).Should().BeEmpty();
        (await AccountAsync(member)).PhoneNumber.Should().Be(account.PhoneNumber, "it is not given a new one every time");
        Factory.AccountDeletionMail.To(EmailFor(phone)).Select(notice => notice.Stage)
            .Should().Equal([AccountDeletionNoticeStage.Completed], "there is no address to write to any more");

        (await SignUpAsync(phone, EmailFor(phone))).Should().Be(HttpStatusCode.Created);
    }

    [PostgresFact]
    public async Task Whoever_was_not_suspended_can_come_back_the_same_day()
    {
        var (phone, member) = await MemberAsync();
        await EraseAsync(member);

        (await AccountAsync(member)).IsAnonymized.Should().BeTrue();
        (await CodesAsync(phone)).Should().BeEmpty();
        (await FollowUpsAsync(member)).Should().Equal([ErasureFollowUpKind.Complaints], "whether anything was kept or not");
        (await SignUpAsync(phone, EmailFor(phone))).Should().Be(HttpStatusCode.Created);
    }

    // ── Steps ────────────────────────────────────────────────────────────────────────────────

    private async Task<(string Phone, ListingPerson Member)> MemberAsync()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        var member = Factory.Person(auth);

        await ChangeAsync(member, user =>
            user.ConfirmEmailVerified(user.Email!, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

        return (phone, member);
    }

    /// <summary>The thirty days are over, and the platform's own sweep comes by.</summary>
    private async Task EraseAsync(ListingPerson member)
    {
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.Services.GetServices<IHostedService>().OfType<AccountErasureSweep>().Single().RunOnceAsync();
        await Factory.DrainOutboxAsync();
    }

    /// <summary>The end of a later pass of that sweep, on another day: it clears codes away once in each.</summary>
    private Task<ErasureFollowUpResult> PassAsync() =>
        new ErasureFollowUpPass(Factory.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger.Instance)
            .RunOnceAsync();

    private Task TimeIsUpAsync(ListingPerson member, ErasureFollowUpKind kind) =>
        Factory.ChangeAsync(async db =>
            (await db.Set<ErasureFollowUp>()
                .SingleAsync(row => row.UserId == UserId.From(member.Id) && row.Kind == kind))
            .AskAgainAt(DateTimeOffset.UtcNow.AddMinutes(-1)));

    private Task ChangeAsync(ListingPerson member, Action<User> change) =>
        Factory.ChangeAsync(async db =>
            change(await db.Set<User>().SingleAsync(user => user.Id == UserId.From(member.Id))));

    private async Task<HttpStatusCode> SignUpAsync(string number, string address)
    {
        Api.ClearAuthentication();
        using var response = await Api.RegisterAsync(RegistrationFor(number) with { Email = address });

        return response.StatusCode;
    }

    // ── What is there ────────────────────────────────────────────────────────────────────────

    private Task<User> AccountAsync(ListingPerson member) =>
        Factory.ReadAsync(db => db.Set<User>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(user => user.Id == UserId.From(member.Id)));

    private Task<List<ErasureFollowUpKind>> FollowUpsAsync(ListingPerson member) =>
        Factory.ReadAsync(async db => (await db.Set<ErasureFollowUp>().AsNoTracking()
                .Where(row => row.UserId == UserId.From(member.Id))
                .Select(row => row.Kind)
                .ToListAsync())
            .Order()
            .ToList());

    /// <summary>How often the security log says that this account was erased.</summary>
    private Task<int> ErasuresAsync(ListingPerson member) =>
        Factory.ReadAsync(db => db.Set<SecurityEvent>().IgnoreQueryFilters().CountAsync(entry =>
            entry.UserId == UserId.From(member.Id) && entry.Type == SecurityEventType.AccountErased));

    /// <summary>What is held of a number and of the address that goes with it, and until when.</summary>
    private Task<List<(BannedContactKind Kind, DateOnly EndsOn)>> CodesAsync(string phone)
    {
        var fingerprints = Factory.Services.GetRequiredService<IContactFingerprinter>();
        var codes = new[]
        {
            fingerprints.Of(EmailAddress.Create(EmailFor(phone))), fingerprints.Of(PhoneNumber.Create(phone))
        };

        return Factory.ReadAsync(async db => (await db.Set<BannedContact>().AsNoTracking()
                .Where(contact => codes.Contains(contact.Fingerprint))
                .ToListAsync())
            .Select(contact => (contact.Kind, contact.EndsOn))
            .Order()
            .ToList());
    }
}
