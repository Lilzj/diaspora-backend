using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Models;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.ValueObjects;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.Infrastructure.Identity.Options;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.ValueObjects;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Identity;

/// <summary>
/// The sweep that erases an account when its wait ends — 21 Dec 2026. It asks again at the end: an
/// account signed in since is left alone, one still holding money or a group is postponed and its
/// member told, and one member's failure does not cost the rest of the batch their erasure.
/// </summary>
public sealed class AccountErasureSweepTests
{
    private static readonly DateTimeOffset Requested = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Due = Requested.AddDays(30);

    [Fact]
    public async Task A_deletion_not_yet_due_is_left_alone()
    {
        var harness = new Harness(Due.AddMinutes(-1));
        var member = harness.Waiting("amara@example.com");

        var pass = await harness.RunAsync();

        pass.Should().Be(AccountErasurePass.Nothing);
        harness.Erasure.Asked.Should().BeEmpty();
        member.DeletionScheduledFor.Should().Be(Due);
    }

    [Fact]
    public async Task A_member_who_signed_in_during_the_wait_is_not_erased()
    {
        var harness = new Harness(Due.AddDays(1));
        var member = harness.Waiting("amara@example.com");
        member.CancelDeletion();

        await harness.RunAsync();

        harness.Erasure.Asked.Should().BeEmpty();
        member.IsAnonymized.Should().BeFalse();
    }

    [Fact]
    public async Task A_due_account_is_erased_recorded_and_told_at_the_address_it_had()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");

        var pass = await harness.RunAsync();

        pass.Should().Be(new AccountErasurePass(1, 0, 0));
        harness.Erasure.Asked.Should().Equal(member.Id.Value);
        member.IsAnonymized.Should().BeTrue();
        member.DeletionScheduledFor.Should().BeNull();

        var recorded = harness.SecurityEvents.Written.Should().ContainSingle().Subject;
        recorded.Type.Should().Be(SecurityEventType.AccountErased);
        recorded.Severity.Should().Be(SecurityEventSeverity.Critical);
        await harness.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());

        // The erasure removed the address; the last email goes to the one noted before it.
        member.Email.Should().BeNull();
        var notice = harness.Mailer.Sent.Should().ContainSingle().Subject;
        notice.Address.Should().Be("amara@example.com");
        notice.Stage.Should().Be(AccountDeletionNoticeStage.Completed);
        harness.Mailer.SavedBeforeSending.Should().Equal(true);
    }

    [Fact]
    public async Task An_account_with_no_confirmed_address_is_erased_and_emailed_nothing()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com", emailConfirmed: false);

        await harness.RunAsync();

        member.IsAnonymized.Should().BeTrue();
        harness.Mailer.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Something_unsettled_at_the_end_postpones_the_erasure_and_tells_the_member_what()
    {
        var now = Due.AddMinutes(5);
        var harness = new Harness(now);
        var member = harness.Waiting("amara@example.com");
        var blocker = new AccountDeletionBlocker(
            "Financial", AccountDeletionBlockerKind.WalletBalance, "Your GBP wallet holds 25.00 GBP. Withdraw or spend it first.");
        harness.Blockers[member.Id.Value] = [blocker];

        var pass = await harness.RunAsync();

        pass.Should().Be(new AccountErasurePass(0, 1, 0));
        harness.Erasure.Asked.Should().BeEmpty("nothing is erased while money is still held");
        member.DeletionScheduledFor.Should().Be(now.AddDays(7));
        member.EnsureCanAuthenticate().Error.Should().Be(UserErrors.AccountDeletionScheduled, "the account stays hidden");

        var recorded = harness.SecurityEvents.Written.Should().ContainSingle().Subject;
        recorded.Type.Should().Be(SecurityEventType.AccountDeletionPostponed);
        recorded.Metadata!["blockers"].Should().Be("Financial:WalletBalance");

        var notice = harness.Mailer.Sent.Should().ContainSingle().Subject;
        notice.Stage.Should().Be(AccountDeletionNoticeStage.Postponed);
        notice.DeletesOn.Should().Be(now.AddDays(7));
        notice.Outstanding.Should().Equal(blocker.Description);
        harness.Mailer.SavedBeforeSending.Should().Equal(true);
    }

    [Fact]
    public async Task A_module_that_could_not_be_checked_keeps_the_account_due_and_tells_nobody()
    {
        // Not erased without the answer, and not moved back a week or emailed about a failure that
        // was the platform's, not something the member can settle.
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");
        harness.Blockers[member.Id.Value] =
            [new AccountDeletionBlocker("Financial", AccountDeletionBlockerKind.CheckUnavailable, "We could not check.")];

        var pass = await harness.RunAsync();

        pass.Should().Be(new AccountErasurePass(0, 0, 1));
        harness.Erasure.Asked.Should().BeEmpty();
        member.DeletionScheduledFor.Should().Be(Due, "the next pass asks again");
        harness.SecurityEvents.Written.Should().BeEmpty();
        harness.Mailer.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Only_what_the_member_can_settle_is_listed_when_some_checks_could_not_run()
    {
        var now = Due.AddMinutes(5);
        var harness = new Harness(now);
        var member = harness.Waiting("amara@example.com");
        var community = new AccountDeletionBlocker(
            "CommunityProgramme", AccountDeletionBlockerKind.OwnsCommunityWithMembers, "You own Nigerians in Leeds.");
        harness.Blockers[member.Id.Value] =
        [
            new AccountDeletionBlocker("Financial", AccountDeletionBlockerKind.CheckUnavailable, "We could not check."),
            community
        ];

        await harness.RunAsync();

        member.DeletionScheduledFor.Should().Be(now.AddDays(7));
        harness.Mailer.Sent.Should().ContainSingle().Which.Outstanding.Should().Equal(community.Description);
    }

    [Fact]
    public async Task The_postponement_is_the_deployments()
    {
        var now = Due.AddMinutes(5);
        var harness = new Harness(now, new IdentityModuleOptions { AccountDeletionPostponeDays = 3 });
        var member = harness.Waiting("amara@example.com");
        harness.Blockers[member.Id.Value] =
            [new AccountDeletionBlocker("Jobs", AccountDeletionBlockerKind.OwnsEmployerWithMembers, "You own Acme.")];

        await harness.RunAsync();

        member.DeletionScheduledFor.Should().Be(now.AddDays(3));
    }

    [Fact]
    public async Task One_failing_account_does_not_stop_the_batch()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var failing = harness.Waiting("first@example.com");
        var next = harness.Waiting("second@example.com");
        harness.Erasure.Throwing.Add(failing.Id.Value);

        var pass = await harness.RunAsync();

        pass.Should().Be(new AccountErasurePass(1, 0, 1));
        next.IsAnonymized.Should().BeTrue();
        failing.IsDeletionDue(harness.Clock.UtcNow).Should().BeTrue("the next pass tries it again");
    }

    [Fact]
    public async Task An_account_identity_did_not_anonymise_stays_due_and_nobody_is_told_it_is_gone()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");
        harness.Erasure.IdentityFails.Add(member.Id.Value);

        var pass = await harness.RunAsync();

        pass.Should().Be(new AccountErasurePass(0, 0, 1));
        member.IsAnonymized.Should().BeFalse();
        member.DeletionScheduledFor.Should().Be(Due);
        harness.SecurityEvents.Written.Should().BeEmpty();
        harness.Mailer.Sent.Should().BeEmpty();

        // What the other modules managed is kept: each of them can be asked again.
        await harness.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Another_module_that_failed_is_named_on_the_record_and_the_account_is_still_erased()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");
        harness.Erasure.OtherFailures = ["Housing"];

        var pass = await harness.RunAsync();

        pass.Erased.Should().Be(1);
        member.IsAnonymized.Should().BeTrue();
        harness.SecurityEvents.Written.Should().ContainSingle()
            .Which.Metadata!["failed"].Should().Be("Housing");
        harness.FollowUps.Of(member).Should().Contain((ErasureFollowUpKind.Review, harness.Clock.UtcNow.AddDays(1)),
            "nobody else would ever ask it again");
    }

    // ── What an erasure leaves to come back for (23 Dec 2026) ────────────────────────────────

    /// <summary>
    /// Every member is told that some records stay for twelve months, whether there are any or not. So every erased
    /// account is gone through again when they are over, and a note for some of them only would say what the words do not.
    /// </summary>
    [Fact]
    public async Task Every_erased_account_is_noted_for_the_end_of_the_twelve_months()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");

        await harness.RunAsync();

        harness.FollowUps.Of(member).Should().Equal(
            (ErasureFollowUpKind.Complaints, harness.Clock.UtcNow.AddDays(365)));
        harness.FollowUps.OnSave.Should().Be(1, "it is saved with the erasure and not after it");
        harness.Erasure.AskedAgain.Should().BeEmpty("its day has not come");
    }

    [Fact]
    public async Task Something_kept_until_a_review_ends_is_asked_about_the_next_day()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");
        harness.Erasure.Kept =
        [
            new ErasureResult("Guides", "guides under review", ErasureOutcome.Retained, 1, "Until then.")
            {
                Until = ErasureRetentionEnd.ReviewEnds
            }
        ];

        await harness.RunAsync();

        harness.FollowUps.Of(member).Should().BeEquivalentTo(
        [
            (ErasureFollowUpKind.Review, harness.Clock.UtcNow.AddDays(1)),
            (ErasureFollowUpKind.Complaints, harness.Clock.UtcNow.AddDays(365))
        ]);
    }

    [Fact]
    public async Task What_ends_with_something_else_than_a_review_is_not_asked_about_the_next_day()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");
        harness.Erasure.Kept =
        [
            new ErasureResult("Guides", "guides under review", ErasureOutcome.NothingHeld, 0)
            {
                Until = ErasureRetentionEnd.ReviewEnds
            },
            new ErasureResult("Trust", "strikes", ErasureOutcome.Retained, 2, "For twelve months.")
            {
                Until = ErasureRetentionEnd.ComplaintsPeriodEnds
            },
            new ErasureResult("Financial", "ledger", ErasureOutcome.Retained, 5, "For seven years.")
            {
                Until = ErasureRetentionEnd.FinancialPeriodEnds
            },
            new ErasureResult("Bookmarks", "reports you made", ErasureOutcome.Retained, 1, "For good.")
        ];

        await harness.RunAsync();

        harness.FollowUps.Of(member).Select(followUp => followUp.Kind).Should().Equal(ErasureFollowUpKind.Complaints);
    }

    [Fact]
    public async Task An_account_that_was_not_erased_is_noted_for_nothing()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var postponed = harness.Waiting("first@example.com");
        harness.Blockers[postponed.Id.Value] =
            [new AccountDeletionBlocker("Jobs", AccountDeletionBlockerKind.OwnsEmployerWithMembers, "You own Acme.")];
        var stopped = harness.Waiting("second@example.com");
        harness.Erasure.IdentityFails.Add(stopped.Id.Value);

        await harness.RunAsync();

        harness.FollowUps.All.Should().BeEmpty();
    }

    /// <summary>
    /// One pass does both, in this order, under one lease. What it did about the accounts erased before is told apart.
    /// </summary>
    [Fact]
    public async Task A_pass_ends_with_the_accounts_whose_day_has_come()
    {
        var harness = new Harness(Due.AddMinutes(5));
        var member = harness.Waiting("amara@example.com");
        await harness.RunAsync();

        harness.Clock.Advance(TimeSpan.FromDays(365));
        var pass = await harness.RunAsync();

        pass.Should().Be(AccountErasurePass.Nothing with { FollowUps = new ErasureFollowUpResult(1, 0, 0) });
        harness.Erasure.Asked.Should().Equal([member.Id.Value], "it was erased once");
        harness.Erasure.AskedAgain.Should().Equal((member.Id.Value, true));
        harness.FollowUps.All.Should().BeEmpty();
        harness.SecurityEvents.Written.Should().ContainSingle("nobody is erased twice");
        harness.Mailer.Sent.Should().ContainSingle("there is no address any more");
    }

    // ── The harness ──────────────────────────────────────────────────────────────────────────

    private sealed class Harness
    {
        private readonly Dictionary<UserId, User> _members = [];
        private readonly IdentityModuleOptions _options;
        private bool _saved;

        public Harness(DateTimeOffset now, IdentityModuleOptions? options = null)
        {
            Clock = new FakeClock(now);
            _options = options ?? new IdentityModuleOptions();
            Mailer = new RecordingMailer(() => _saved);
            Erasure = new FakeErasure(_members);

            UnitOfWork.When(unit => unit.SaveChangesAsync(Arg.Any<CancellationToken>())).Do(_ =>
            {
                _saved = true;
                FollowUps.OnSave ??= FollowUps.All.Count;
            });
        }

        public FakeClock Clock { get; }

        public FakeErasure Erasure { get; }

        public RecordingMailer Mailer { get; }

        public RecordingSecurityEvents SecurityEvents { get; } = new();

        public InMemoryFollowUps FollowUps { get; } = new();

        public IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

        public Dictionary<Guid, IReadOnlyList<AccountDeletionBlocker>> Blockers { get; } = [];

        /// <summary>A member who asked for their deletion at <see cref="Requested"/>.</summary>
        public User Waiting(string email, bool emailConfirmed = true)
        {
            var member = IdentityTestData.LimitedAccessUser(Requested);
            var address = EmailAddress.Create(email);

            member.SetEmail(address, Requested);
            if (emailConfirmed)
            {
                member.ConfirmEmailVerified(address, Requested);
            }

            member.ScheduleDeletion(Requested, TimeSpan.FromDays(30));
            member.ClearDomainEvents();

            _members[member.Id] = member;
            return member;
        }

        public Task<AccountErasurePass> RunAsync()
        {
            var services = new ServiceCollection();

            services.AddSingleton<IClock>(Clock);
            services.AddSingleton(Users());
            services.AddSingleton(Due());
            services.AddSingleton<ISecurityEventWriter>(SecurityEvents);
            services.AddSingleton(UnitOfWork);
            services.AddSingleton<IAccountErasureService>(Erasure);
            services.AddSingleton(BlockerService());
            services.AddSingleton<IAccountDeletionMailer>(Mailer);
            services.AddSingleton<IErasureFollowUps>(FollowUps);
            services.AddSingleton(FollowUpHarness.Accounts(_members));
            services.AddSingleton(FollowUpHarness.Retention());
            services.AddSingleton(Substitute.For<IBannedContacts>());

            var provider = services.BuildServiceProvider();

            var sweep = new AccountErasureSweep(
                provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(_options),
                NullLogger<AccountErasureSweep>.Instance);

            return sweep.RunOnceAsync(CancellationToken.None);
        }

        private IUserRepository Users()
        {
            var users = Substitute.For<IUserRepository>();

            users.GetByIdAsync(default!, default).ReturnsForAnyArgs(call =>
                Task.FromResult(_members.GetValueOrDefault(call.ArgAt<UserId>(0))));

            return users;
        }

        private IDueAccountDeletions Due()
        {
            var due = Substitute.For<IDueAccountDeletions>();

            due.ListDueDeletionsAsync(default, default, default).ReturnsForAnyArgs(call =>
                Task.FromResult<IReadOnlyList<UserId>>(
                [
                    .. _members.Values
                        .Where(member => member.IsDeletionDue(call.ArgAt<DateTimeOffset>(0)))
                        .Select(member => member.Id)
                ]));

            return due;
        }

        private IAccountDeletionBlockerService BlockerService()
        {
            var service = Substitute.For<IAccountDeletionBlockerService>();

            service.FindAsync(default, default).ReturnsForAnyArgs(call =>
                Task.FromResult(Blockers.GetValueOrDefault(call.ArgAt<Guid>(0)) ?? []));

            return service;
        }
    }

    /// <summary>
    /// Does to the account what Identity's erasure does, or fails the way a test asks: by throwing, or
    /// by reporting that Identity could not finish and leaving the account as it was.
    /// </summary>
    private sealed class FakeErasure(Dictionary<UserId, User> members) : IAccountErasureService
    {
        private long _placeholders = 10_000_000_000;

        public List<Guid> Asked { get; } = [];

        public HashSet<Guid> Throwing { get; } = [];

        public HashSet<Guid> IdentityFails { get; } = [];

        public IReadOnlyList<string> OtherFailures { get; set; } = [];

        /// <summary>What the modules say they kept.</summary>
        public IReadOnlyList<ErasureResult> Kept { get; set; } = [];

        /// <summary>Who was gone through again, and whether the twelve months were over.</summary>
        public List<(Guid Account, bool ComplaintsPeriodOver)> AskedAgain { get; } = [];

        public Task<AccountErasureReceipt> PreviewAsync(Guid userId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The sweep never previews.");

        public Task<AccountErasureReceipt> EraseAgainAsync(
            Guid userId, bool complaintsPeriodOver, CancellationToken cancellationToken = default)
        {
            AskedAgain.Add((userId, complaintsPeriodOver));

            return Task.FromResult(Receipt(userId, []));
        }

        public Task<AccountErasureReceipt> EraseAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            Asked.Add(userId);

            if (Throwing.Contains(userId))
            {
                throw new InvalidOperationException("The database went away.");
            }

            if (IdentityFails.Contains(userId))
            {
                return Task.FromResult(Receipt(userId, ["Identity", .. OtherFailures], Kept));
            }

            members[UserId.From(userId)].Anonymize(
                PhoneNumber.Create($"+999{++_placeholders:D11}"), FullName.Create("Deleted member"), DateTimeOffset.UtcNow);

            return Task.FromResult(Receipt(userId, OtherFailures, Kept));
        }

        private static AccountErasureReceipt Receipt(
            Guid userId, IReadOnlyList<string> failures, IReadOnlyList<ErasureResult>? kept = null) =>
            new(userId, DateTimeOffset.UtcNow, false,
                [.. kept ?? [], new ErasureResult("Identity", "account", ErasureOutcome.Anonymized, 1)], [], failures);
    }

    private sealed class RecordingMailer(Func<bool> saved) : IAccountDeletionMailer
    {
        public List<AccountDeletionNotice> Sent { get; } = [];

        public List<bool> SavedBeforeSending { get; } = [];

        public bool IsConfigured => true;

        public Task<bool> SendNoticeAsync(AccountDeletionNotice notice, CancellationToken cancellationToken = default)
        {
            Sent.Add(notice);
            SavedBeforeSending.Add(saved());
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingSecurityEvents : ISecurityEventWriter
    {
        public List<SecurityEventDraft> Written { get; } = [];

        public Task WriteAsync(SecurityEventDraft draft, CancellationToken cancellationToken = default)
        {
            Written.Add(draft);
            return Task.CompletedTask;
        }
    }
}
