using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.Persistence.Identity;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Identity;

/// <summary>
/// The pass that comes back for what an erased account left for a while (23 Dec 2026): who is asked again, what is
/// remembered when something is not finished, and what it costs when nothing is due. What the modules then delete is the
/// integration suite's to show.
/// </summary>
public sealed class ErasureFollowUpPassTests
{
    private static readonly DateTimeOffset Erased = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Tomorrow = Erased.AddDays(1);
    private static readonly DateTimeOffset AYearLater = Erased.AddDays(365);

    [Fact]
    public async Task What_is_not_due_is_left_alone()
    {
        var harness = new FollowUpHarness(Tomorrow.AddMinutes(-1));
        harness.ErasedAccount(ErasureFollowUpKind.Review, ErasureFollowUpKind.Complaints);

        (await harness.RunAsync()).Should().Be(ErasureFollowUpResult.Nothing);

        harness.Asked.Should().BeEmpty();
        harness.FollowUps.All.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_review_that_has_ended_is_finished_and_the_twelve_months_are_still_to_come()
    {
        var harness = new FollowUpHarness(Tomorrow);
        var member = harness.ErasedAccount(ErasureFollowUpKind.Review, ErasureFollowUpKind.Complaints);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(1, 0, 0));

        harness.Asked.Should().Equal((member.Id.Value, false));
        harness.FollowUps.Of(member).Should().Equal((ErasureFollowUpKind.Complaints, AYearLater));
    }

    [Fact]
    public async Task A_review_that_goes_on_is_asked_about_again_every_day_until_it_ends()
    {
        var harness = new FollowUpHarness(Tomorrow);
        var member = harness.ErasedAccount(ErasureFollowUpKind.Review, ErasureFollowUpKind.Complaints);
        harness.UnderReview.Add(member.Id.Value);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(0, 1, 0));
        harness.FollowUps.Of(member).Should().Contain((ErasureFollowUpKind.Review, Tomorrow.AddDays(1)));

        // Not again the same day.
        harness.Clock.Advance(TimeSpan.FromHours(23));
        (await harness.RunAsync()).Should().Be(ErasureFollowUpResult.Nothing);
        harness.Asked.Should().HaveCount(1);

        harness.Clock.Advance(TimeSpan.FromHours(1));
        harness.UnderReview.Clear();
        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(1, 0, 0));
        harness.FollowUps.Of(member).Select(followUp => followUp.Kind).Should().Equal(ErasureFollowUpKind.Complaints);
    }

    [Fact]
    public async Task When_the_twelve_months_are_over_an_account_is_gone_through_once_and_nothing_is_left_to_come_back_for()
    {
        // Its review was never found to have ended, because no pass ran in between: both are due.
        var harness = new FollowUpHarness(AYearLater);
        var member = harness.ErasedAccount(ErasureFollowUpKind.Review, ErasureFollowUpKind.Complaints);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(1, 0, 0));

        harness.Asked.Should().Equal([(member.Id.Value, true)], "one time through answers both");
        harness.FollowUps.All.Should().BeEmpty();

        (await harness.RunAsync()).Should().Be(ErasureFollowUpResult.Nothing);
        harness.Asked.Should().HaveCount(1);
    }

    /// <summary>
    /// A case that is still open is under review whatever its age. Everything else went on the day; what is left is
    /// asked about every day, by somebody who knows that the twelve months are over.
    /// </summary>
    [Fact]
    public async Task A_case_that_is_open_when_the_twelve_months_are_over_keeps_the_account_on_the_list()
    {
        var harness = new FollowUpHarness(AYearLater);
        var member = harness.ErasedAccount(ErasureFollowUpKind.Complaints);
        harness.UnderReview.Add(member.Id.Value);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(0, 1, 0));
        harness.FollowUps.Of(member).Should().Equal((ErasureFollowUpKind.Complaints, AYearLater.AddDays(1)));

        harness.Clock.Advance(TimeSpan.FromDays(1));
        harness.UnderReview.Clear();
        await harness.RunAsync();

        harness.Asked.Should().Equal((member.Id.Value, true), (member.Id.Value, true));
        harness.FollowUps.All.Should().BeEmpty();
    }

    [Fact]
    public async Task A_module_that_fails_keeps_the_account_due_and_the_next_pass_asks_again()
    {
        var harness = new FollowUpHarness(Tomorrow);
        var member = harness.ErasedAccount(ErasureFollowUpKind.Review);
        harness.Failing.Add(member.Id.Value);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(0, 0, 1));
        harness.FollowUps.Of(member).Should().Equal((ErasureFollowUpKind.Review, Tomorrow));

        harness.Clock.Advance(TimeSpan.FromHours(1));
        harness.Failing.Clear();
        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(1, 0, 0));
        harness.Asked.Should().HaveCount(2);
    }

    /// <summary>
    /// A pass takes the fifty that have waited longest. Fifty accounts that fail every time must not be the only ones
    /// it ever gets to, so a failure goes to the back of the queue.
    /// </summary>
    [Fact]
    public async Task Accounts_that_keep_failing_do_not_keep_the_others_waiting()
    {
        var harness = new FollowUpHarness(Tomorrow.AddHours(2));

        for (var number = 0; number < 50; number++)
        {
            harness.Failing.Add(harness.ErasedAccount(Tomorrow, ErasureFollowUpKind.Review).Id.Value);
        }

        var patient = harness.ErasedAccount(Tomorrow.AddHours(1), ErasureFollowUpKind.Review);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(0, 0, 50));
        harness.Asked.Should().NotContain((patient.Id.Value, false));

        harness.Clock.Advance(TimeSpan.FromHours(1));
        (await harness.RunAsync()).Finished.Should().Be(1);
        harness.FollowUps.Of(patient).Should().BeEmpty();
    }

    [Fact]
    public async Task One_account_that_throws_does_not_cost_the_next_one_its_turn()
    {
        var harness = new FollowUpHarness(Tomorrow);
        var first = harness.ErasedAccount(ErasureFollowUpKind.Review);
        var second = harness.ErasedAccount(ErasureFollowUpKind.Review);
        harness.Throwing.Add(first.Id.Value);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(1, 0, 1));

        harness.FollowUps.Of(first).Should().ContainSingle("it is found again by the next pass");
        harness.FollowUps.Of(second).Should().BeEmpty();
    }

    /// <summary>
    /// Everything this pass asks for is a deletion. Whatever put somebody who has an account on the list, it must not
    /// cost them what they have.
    /// </summary>
    [Fact]
    public async Task Somebody_who_still_has_an_account_loses_nothing()
    {
        var harness = new FollowUpHarness(AYearLater);
        var member = harness.MemberWithAnAccount(AYearLater, ErasureFollowUpKind.Complaints);

        (await harness.RunAsync()).Should().Be(new ErasureFollowUpResult(0, 0, 1));

        harness.Asked.Should().BeEmpty();
        harness.FollowUps.Of(member).Should().Equal((ErasureFollowUpKind.Complaints, AYearLater.AddDays(1)));
    }

    /// <summary>
    /// The pass runs every hour of every day, and on nearly all of them there is nothing to do. It asks which accounts
    /// are due, and once a day it lets go of the addresses and numbers that may be used again.
    /// </summary>
    [Fact]
    public async Task With_nothing_due_a_pass_asks_one_question_and_once_a_day_a_second()
    {
        var harness = new FollowUpHarness(new DateTimeOffset(2026, 12, 23, 22, 0, 0, TimeSpan.Zero));
        var pass = harness.Pass();

        await pass.RunOnceAsync();
        harness.FollowUps.Questions.Should().Be(1);
        await harness.Banned.Received(1).DeleteEndedAsync(new DateOnly(2026, 12, 23), Arg.Any<CancellationToken>());

        harness.Clock.Advance(TimeSpan.FromHours(1));
        await pass.RunOnceAsync();
        harness.FollowUps.Questions.Should().Be(2);
        harness.Banned.ReceivedCalls().Should().HaveCount(1, "it was done today");

        harness.Clock.Advance(TimeSpan.FromHours(1));
        await pass.RunOnceAsync();
        await harness.Banned.Received(1).DeleteEndedAsync(new DateOnly(2026, 12, 24), Arg.Any<CancellationToken>());

        harness.Asked.Should().BeEmpty();
        await harness.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_database_that_is_gone_is_the_next_passes_to_find()
    {
        var harness = new FollowUpHarness(Tomorrow);
        harness.ErasedAccount(ErasureFollowUpKind.Review);
        harness.FollowUps.IsAway = true;

        (await harness.RunAsync()).Should().Be(ErasureFollowUpResult.Nothing, "and what the sweep did before it is still told");

        harness.FollowUps.IsAway = false;
        (await harness.RunAsync()).Finished.Should().Be(1);
    }

    // ── Who may not come back, and until when ────────────────────────────────────────────────

    private static readonly TimeSpan Longest = TimeSpan.FromDays(365);
    private static readonly DateOnly LongestDay = new(2027, 12, 23);

    [Fact]
    public void Somebody_who_is_not_suspended_is_held_by_nothing()
    {
        BannedContact.EndFor(IdentityTestData.VerifiedUser(Erased), Erased, Longest).Should().BeNull();

        var locked = IdentityTestData.VerifiedUser(Erased);
        locked.Lock("Somebody tried many passwords.", Erased).IsSuccess.Should().BeTrue();
        BannedContact.EndFor(locked, Erased, Longest).Should().BeNull("a lock protects them, and they did nothing");
    }

    [Theory]
    [InlineData(null, 365)]
    [InlineData(10, 10)]
    [InlineData(364, 364)]
    [InlineData(800, 365)]
    public void A_suspension_holds_until_it_ends_and_never_longer_than_the_twelve_months(int? days, int expected)
    {
        var member = IdentityTestData.VerifiedUser(Erased);
        member.Suspend("Selling what is not theirs.", days is { } length ? Erased.AddDays(length) : null, Erased)
            .IsSuccess.Should().BeTrue();

        BannedContact.EndFor(member, Erased, Longest)
            .Should().Be(DateOnly.FromDateTime(Erased.AddDays(expected).UtcDateTime));
    }

    [Fact]
    public void An_account_staff_closed_takes_the_whole_of_it_and_one_that_is_gone_nothing_more()
    {
        var member = IdentityTestData.VerifiedUser(Erased);
        member.Suspend("For ten days.", Erased.AddDays(10), Erased).IsSuccess.Should().BeTrue();
        member.Disable("It went on.", Erased).IsSuccess.Should().BeTrue();

        BannedContact.EndFor(member, Erased, Longest).Should().Be(LongestDay, "the ten days belonged to the suspension");

        FollowUpHarness.Erase(member);
        BannedContact.EndFor(member, Erased, Longest).Should().BeNull("whatever there was to hold was held then");
    }

    [Fact]
    public void A_code_that_is_held_again_keeps_the_later_day()
    {
        var contact = BannedContact.Until("A1", BannedContactKind.Phone, LongestDay);

        contact.HoldUntil(LongestDay.AddDays(-30));
        contact.EndsOn.Should().Be(LongestDay);

        contact.HoldUntil(LongestDay.AddDays(30));
        contact.EndsOn.Should().Be(LongestDay.AddDays(30));
    }
}

/// <summary>Everything <see cref="ErasureFollowUpPass"/> asks for, in memory.</summary>
internal sealed class FollowUpHarness : IAccountErasureService
{
    private static long _placeholders = 66_000_000_000;

    private readonly Dictionary<UserId, User> _accounts = [];

    public FollowUpHarness(DateTimeOffset now) => Clock = new FakeClock(now);

    public FakeClock Clock { get; }

    public InMemoryFollowUps FollowUps { get; } = new();

    public IBannedContacts Banned { get; } = Substitute.For<IBannedContacts>();

    public IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

    /// <summary>Who was gone through again, and whether the twelve months were over.</summary>
    public List<(Guid Account, bool ComplaintsPeriodOver)> Asked { get; } = [];

    public HashSet<Guid> UnderReview { get; } = [];

    public HashSet<Guid> Failing { get; } = [];

    public HashSet<Guid> Throwing { get; } = [];

    /// <summary>An account erased on 23 December 2026, on the list for these.</summary>
    public User ErasedAccount(params ErasureFollowUpKind[] kinds)
    {
        var member = Account();
        Erase(member);

        foreach (var kind in kinds)
        {
            FollowUps.Add(ErasureFollowUp.For(
                member.Id,
                kind,
                new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)
                    .AddDays(kind == ErasureFollowUpKind.Review ? 1 : 365)));
        }

        return member;
    }

    /// <summary>The same, due at a time of its own.</summary>
    public User ErasedAccount(DateTimeOffset dueAt, ErasureFollowUpKind kind)
    {
        var member = Account();
        Erase(member);
        FollowUps.Add(ErasureFollowUp.For(member.Id, kind, dueAt));

        return member;
    }

    public User MemberWithAnAccount(DateTimeOffset dueAt, ErasureFollowUpKind kind)
    {
        var member = Account();
        FollowUps.Add(ErasureFollowUp.For(member.Id, kind, dueAt));

        return member;
    }

    public ErasureFollowUpPass Pass()
    {
        var services = new ServiceCollection();

        services.AddSingleton<IClock>(Clock);
        services.AddSingleton<IErasureFollowUps>(FollowUps);
        services.AddSingleton<IAccountErasureService>(this);
        services.AddSingleton(Accounts(_accounts));
        services.AddSingleton(Banned);
        services.AddSingleton(UnitOfWork);

        return new ErasureFollowUpPass(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ErasureFollowUpPass>.Instance);
    }

    public Task<ErasureFollowUpResult> RunAsync() => Pass().RunOnceAsync(CancellationToken.None);

    /// <summary>What Identity's erasure leaves of an account.</summary>
    public static void Erase(User member) =>
        member.Anonymize(
                IdentityPrivacy.TombstoneNumber(Interlocked.Increment(ref _placeholders)),
                IdentityPrivacy.TombstoneName(),
                DateTimeOffset.UtcNow)
            .IsSuccess.Should().BeTrue();

    /// <summary>The accounts of a test, erased ones included.</summary>
    public static IErasedAccounts Accounts(Dictionary<UserId, User> accounts)
    {
        var erased = Substitute.For<IErasedAccounts>();

        erased.GetByIdsIncludingErasedAsync(default!, default).ReturnsForAnyArgs(call =>
            Task.FromResult<IReadOnlyList<User>>(
                [.. call.ArgAt<IReadOnlyCollection<UserId>>(0).Where(accounts.ContainsKey).Select(id => accounts[id])]));

        return erased;
    }

    /// <summary>The platform's own twelve months.</summary>
    public static IErasureRetention Retention()
    {
        var retention = Substitute.For<IErasureRetention>();
        retention.Complaints.Returns(TimeSpan.FromDays(365));

        return retention;
    }

    Task<AccountErasureReceipt> IAccountErasureService.PreviewAsync(Guid userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("An erased account is shown to nobody.");

    Task<AccountErasureReceipt> IAccountErasureService.EraseAsync(Guid userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The account is erased. What the pass asks for is the same once more.");

    Task<AccountErasureReceipt> IAccountErasureService.EraseAgainAsync(
        Guid userId, bool complaintsPeriodOver, CancellationToken cancellationToken)
    {
        Asked.Add((userId, complaintsPeriodOver));

        if (Throwing.Contains(userId))
        {
            throw new InvalidOperationException("The database went away.");
        }

        ErasureResult[] results = UnderReview.Contains(userId)
            ?
            [
                new ErasureResult("Community", "posts under review", ErasureOutcome.Retained, 1, "Until then.")
                {
                    Until = ErasureRetentionEnd.ReviewEnds
                }
            ]
            : [new ErasureResult("Identity", "account", ErasureOutcome.Anonymized, 1)];

        return Task.FromResult(new AccountErasureReceipt(
            userId, Clock.UtcNow, false, results, [], Failing.Contains(userId) ? ["Community"] : []));
    }

    private User Account()
    {
        var member = IdentityTestData.LimitedAccessUser(new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero));
        _accounts[member.Id] = member;

        return member;
    }
}

/// <summary>The table, in a list.</summary>
internal sealed class InMemoryFollowUps : IErasureFollowUps
{
    public List<ErasureFollowUp> All { get; } = [];

    /// <summary>How many there were when something was saved for the first time.</summary>
    public int? OnSave { get; set; }

    /// <summary>How often it was asked which accounts are due.</summary>
    public int Questions { get; private set; }

    public bool IsAway { get; set; }

    public IReadOnlyList<(ErasureFollowUpKind Kind, DateTimeOffset DueAt)> Of(User member) =>
        [.. All.Where(followUp => followUp.UserId == member.Id).Select(followUp => (followUp.Kind, followUp.DueAt))];

    public Task<IReadOnlyList<ErasureFollowUp>> ListDueAsync(
        DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        Questions++;

        return IsAway
            ? throw new InvalidOperationException("The database went away.")
            : Task.FromResult<IReadOnlyList<ErasureFollowUp>>(
                [.. All.Where(followUp => followUp.DueAt <= now).OrderBy(followUp => followUp.DueAt).Take(limit)]);
    }

    public Task<IReadOnlyList<ErasureFollowUp>> ListForAccountAsync(
        UserId userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ErasureFollowUp>>([.. All.Where(followUp => followUp.UserId == userId)]);

    public void Add(ErasureFollowUp followUp) => All.Add(followUp);

    public void Remove(ErasureFollowUp followUp) => All.Remove(followUp);
}
