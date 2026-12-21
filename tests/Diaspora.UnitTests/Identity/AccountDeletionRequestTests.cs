using System.Text.Json;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Commands.Privacy;
using Diaspora.Application.Identity.Models;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Policies;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Sessions;
using Diaspora.Domain.Identity.Users;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.SharedKernel.ValueObjects;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Identity;

/// <summary>
/// Asking for an account to be deleted, and seeing what it would do first — 21 Dec 2026. The request
/// no longer erases anything: it hides the account, ends its sessions and starts a wait that signing in
/// cancels. It is refused while money or a group with other members is outstanding. The routes, the
/// sign-in that cancels and the sweep that erases are exercised end to end in the integration suite.
/// </summary>
public sealed class AccountDeletionRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private const string MemberEmail = "amara@example.com";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // ── Refusals ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Without_the_confirmation_word_nothing_is_read_or_spent()
    {
        var harness = new Harness();

        var result = await harness.RequestAsync(confirmation: "delete it");

        result.Error.Code.Should().Be("Identity.Account.DeletionNotConfirmed");
        await harness.Limiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
        harness.Hasher.DidNotReceiveWithAnyArgs().Verify(default!, default!);
        harness.Member.IsDeletionScheduled.Should().BeFalse();
    }

    [Fact]
    public async Task A_wrong_password_is_refused_as_any_credential_is_recorded_and_changes_nothing()
    {
        var harness = new Harness();

        var result = await harness.RequestAsync(password: "Not-The-Password-1");

        result.Error.Should().Be(UserErrors.InvalidCredentials);
        harness.SecurityEvents.Written.Should().ContainSingle()
            .Which.Type.Should().Be(SecurityEventType.LoginFailed);
        await harness.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        harness.Member.IsDeletionScheduled.Should().BeFalse();
        await harness.Revocation.DidNotReceiveWithAnyArgs().RevokeAllAsync(default!, default, default, default);
        harness.Mailer.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task A_sixth_attempt_inside_the_window_is_refused_with_a_wait_before_the_password_is_read()
    {
        var harness = new Harness();
        harness.Limiter.AcquireAsync(default!, default, default, default)
            .ReturnsForAnyArgs(RateLimitLease.Denied(TimeSpan.FromMinutes(12)));

        var result = await harness.RequestAsync();

        result.Error.Type.Should().Be(ErrorType.RateLimited);
        result.Error.Details[Error.RetryAfterDetail].Should().Be(720);
        harness.Hasher.DidNotReceiveWithAnyArgs().Verify(default!, default!);
        harness.Member.IsDeletionScheduled.Should().BeFalse();
    }

    [Fact]
    public async Task The_limit_is_five_attempts_in_fifteen_minutes_per_member()
    {
        var harness = new Harness();

        await harness.RequestAsync();

        await harness.Limiter.Received(1).AcquireAsync(
            DeleteMyAccountCommandHandler.AttemptKey(harness.Member.Id.Value),
            5,
            TimeSpan.FromMinutes(15),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Something_unsettled_refuses_the_request_with_every_blocker_and_changes_nothing()
    {
        var harness = new Harness();
        harness.Blockers.Add(new AccountDeletionBlocker(
            "Financial", AccountDeletionBlockerKind.WalletBalance, "Your GBP wallet holds 25.00 GBP.", Guid.NewGuid(),
            Amount: 25m, Currency: "GBP"));
        harness.Blockers.Add(new AccountDeletionBlocker(
            "CommunityLife", AccountDeletionBlockerKind.OwnsOrganizationWithMembers, "You own Ewe Association."));

        var result = await harness.RequestAsync();

        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Code.Should().Be("Identity.Account.DeletionBlocked");
        result.Error.Details[AccountDeletionErrors.BlockersDetail]
            .Should().BeAssignableTo<IReadOnlyList<AccountDeletionBlocker>>()
            .Which.Should().Equal(harness.Blockers);

        harness.Member.IsDeletionScheduled.Should().BeFalse();
        await harness.Revocation.DidNotReceiveWithAnyArgs().RevokeAllAsync(default!, default, default, default);
        await harness.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
        harness.Mailer.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Blockers_are_asked_for_only_once_the_password_is_proved()
    {
        // What an account holds is told only to its owner.
        var harness = new Harness();

        await harness.RequestAsync(password: "Not-The-Password-1");

        harness.BlockersAsked.Should().Be(0);
    }

    // ── An accepted request ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_accepted_request_hides_the_account_ends_every_session_and_says_when_in_words()
    {
        var harness = new Harness();

        var result = await harness.RequestAsync();

        result.IsSuccess.Should().BeTrue();
        result.Value.RequestedAt.Should().Be(Now);
        result.Value.ScheduledFor.Should().Be(Now.AddDays(30));
        result.Value.WaitDays.Should().Be(30);
        result.Value.Message.Should().Be("Your account will be deleted on 20 Jan 2027. Sign in before then to cancel.");
        result.Value.Results.Should().BeEmpty("nothing is erased when the deletion is asked for");
        result.Value.Failures.Should().BeEmpty();

        harness.Member.DeletionScheduledFor.Should().Be(Now.AddDays(30));
        await harness.Revocation.Received(1).RevokeAllAsync(
            harness.Member.Id, SessionRevocationReason.AccountDeletionRequested, Now, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_accepted_request_is_recorded_and_saved_once()
    {
        var harness = new Harness();

        await harness.RequestAsync();

        var recorded = harness.SecurityEvents.Written.Should().ContainSingle().Subject;
        recorded.Type.Should().Be(SecurityEventType.AccountDeletionRequested);
        recorded.SessionId.Should().Be(harness.Session);
        recorded.Metadata!["scheduledFor"].Should().Be("2027-01-20T09:00:00.0000000+00:00");
        await harness.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_member_is_emailed_the_date_once_the_request_is_stored()
    {
        var harness = new Harness();

        await harness.RequestAsync();

        var notice = harness.Mailer.Sent.Should().ContainSingle().Subject;
        notice.Address.Should().Be(MemberEmail);
        notice.Stage.Should().Be(AccountDeletionNoticeStage.Requested);
        notice.DeletesOn.Should().Be(Now.AddDays(30));
        harness.Mailer.SavedBeforeSending.Should().Equal(true);
    }

    [Fact]
    public async Task An_address_the_member_never_confirmed_is_not_emailed()
    {
        var harness = new Harness(emailConfirmed: false);

        var result = await harness.RequestAsync();

        result.IsSuccess.Should().BeTrue();
        harness.Mailer.Sent.Should().BeEmpty("an address nobody proved may not be the member's");
    }

    [Fact]
    public async Task The_wait_is_the_deployments()
    {
        var harness = new Harness { Wait = TimeSpan.FromDays(14) };

        var result = await harness.RequestAsync();

        result.Value.ScheduledFor.Should().Be(Now.AddDays(14));
        result.Value.WaitDays.Should().Be(14);
    }

    // ── The preview ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_preview_keeps_every_field_of_the_receipt_and_adds_the_wait_and_the_blockers()
    {
        var harness = new Harness();
        var receipt = new AccountErasureReceipt(
            harness.Member.Id.Value,
            CompletedAt: null,
            IsPreview: true,
            [new ErasureResult("Identity", "account", ErasureOutcome.Anonymized, 1)],
            ["Housing"],
            []);
        harness.Erasure.PreviewAsync(harness.Member.Id.Value, Arg.Any<CancellationToken>()).Returns(receipt);
        harness.Blockers.Add(new AccountDeletionBlocker(
            "Jobs", AccountDeletionBlockerKind.OwnsEmployerWithMembers, "You are the only owner of Acme."));

        var preview = (await harness.PreviewAsync()).Value;

        preview.UserId.Should().Be(receipt.UserId);
        preview.CompletedAt.Should().BeNull();
        preview.IsPreview.Should().BeTrue();
        preview.Results.Should().Equal(receipt.Results);
        preview.ModulesWithoutErasureProvider.Should().Equal("Housing");
        preview.Failures.Should().BeEmpty();
        preview.IsComplete.Should().BeTrue();

        preview.CanRequest.Should().BeFalse();
        preview.Blockers.Should().Equal(harness.Blockers);
        preview.WaitDays.Should().Be(30);
        preview.WouldBeDeletedOn.Should().Be(Now.AddDays(30));
    }

    [Fact]
    public async Task With_nothing_to_settle_the_preview_says_the_request_can_be_made_and_changes_nothing()
    {
        var harness = new Harness();
        harness.Erasure.PreviewAsync(default, default).ReturnsForAnyArgs(
            new AccountErasureReceipt(harness.Member.Id.Value, null, true, [], [], []));

        var preview = (await harness.PreviewAsync()).Value;

        preview.CanRequest.Should().BeTrue();
        preview.Blockers.Should().BeEmpty();
        await harness.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
        await harness.Erasure.DidNotReceiveWithAnyArgs().EraseAsync(default, default);
    }

    // ── On the wire ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_preview_reads_as_the_receipt_the_installed_app_expects_with_the_new_fields_beside_it()
    {
        var preview = new AccountDeletionPreview(
            Guid.NewGuid(), null, true, [], [], [], false, 30, Now.AddDays(30),
            [new AccountDeletionBlocker("Financial", AccountDeletionBlockerKind.PendingRefund, "A refund.")]);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(preview, Web));
        var names = json.RootElement.EnumerateObject().Select(property => property.Name).ToList();

        names.Should().Contain(
        [
            "userId", "completedAt", "isPreview", "results", "modulesWithoutErasureProvider", "failures",
            "isComplete", "canRequest", "waitDays", "wouldBeDeletedOn", "blockers"
        ]);
        json.RootElement.GetProperty("blockers")[0].GetProperty("kind").GetString()
            .Should().Be("PendingRefund", "a client should not need a table to read a blocker");
    }

    [Fact]
    public void The_schedule_carries_empty_results_and_failures_so_the_installed_app_still_draws_its_screen()
    {
        var schedule = new AccountDeletionSchedule(Now, Now.AddDays(30), 30, "Your account will be deleted.");

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(schedule, Web));

        json.RootElement.GetProperty("results").GetArrayLength().Should().Be(0);
        json.RootElement.GetProperty("failures").GetArrayLength().Should().Be(0);
        json.RootElement.GetProperty("scheduledFor").GetDateTimeOffset().Should().Be(Now.AddDays(30));
    }

    // ── The harness ──────────────────────────────────────────────────────────────────────────

    private static User Member(bool emailConfirmed)
    {
        var user = IdentityTestData.VerifiedUser(Now);
        var email = EmailAddress.Create(MemberEmail);

        user.SetEmail(email, Now);
        if (emailConfirmed)
        {
            user.ConfirmEmailVerified(email, Now);
        }

        user.ClearDomainEvents();
        return user;
    }

    private sealed class Harness
    {
        private bool _saved;

        public Harness(bool emailConfirmed = true)
        {
            Member = AccountDeletionRequestTests.Member(emailConfirmed);
            Mailer = new RecordingMailer(() => _saved);

            Limiter.AcquireAsync(default!, default, default, default)
                .ReturnsForAnyArgs(RateLimitLease.Allowed(4));

            Hasher.Verify(default!, default!).ReturnsForAnyArgs(call =>
                call.ArgAt<string>(1) == IdentityTestData.ValidPassword
                    ? PasswordVerificationOutcome.Succeeded
                    : PasswordVerificationOutcome.Failed);

            Revocation.RevokeAllAsync(default!, default, default, default).ReturnsForAnyArgs(2);

            UnitOfWork.When(unit => unit.SaveChangesAsync(Arg.Any<CancellationToken>())).Do(_ => _saved = true);
        }

        public User Member { get; }

        public SessionId Session { get; } = SessionId.New();

        public FakeClock Clock { get; } = new(Now);

        public TimeSpan Wait { get; init; } = TimeSpan.FromDays(30);

        public RecordingMailer Mailer { get; }

        public RecordingSecurityEvents SecurityEvents { get; } = new();

        public List<AccountDeletionBlocker> Blockers { get; } = [];

        public int BlockersAsked { get; private set; }

        public ISubjectRateLimiter Limiter { get; } = Substitute.For<ISubjectRateLimiter>();

        public IPasswordHasher Hasher { get; } = Substitute.For<IPasswordHasher>();

        public IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

        public ISessionRevocationService Revocation { get; } = Substitute.For<ISessionRevocationService>();

        public IAccountErasureService Erasure { get; } = Substitute.For<IAccountErasureService>();

        public Task<Result<AccountDeletionSchedule>> RequestAsync(
            string password = IdentityTestData.ValidPassword, string confirmation = "DELETE") =>
            new DeleteMyAccountCommandHandler(
                    Users(), Hasher, BlockerService(), Revocation, Mailer, Limiter, Current(), SecurityEvents,
                    Policies(), UnitOfWork, Clock, NullLogger<DeleteMyAccountCommandHandler>.Instance)
                .Handle(new DeleteMyAccountCommand(password, confirmation), CancellationToken.None);

        public Task<Result<AccountDeletionPreview>> PreviewAsync() =>
            new PreviewMyAccountDeletionQueryHandler(Erasure, BlockerService(), Policies(), Current(), Clock)
                .Handle(new PreviewMyAccountDeletionQuery(), CancellationToken.None);

        private IAccountDeletionBlockerService BlockerService()
        {
            var service = Substitute.For<IAccountDeletionBlockerService>();
            service.FindAsync(Member.Id.Value, Arg.Any<CancellationToken>()).Returns(_ =>
            {
                BlockersAsked++;
                return Task.FromResult<IReadOnlyList<AccountDeletionBlocker>>([.. Blockers]);
            });
            return service;
        }

        private IUserRepository Users()
        {
            var users = Substitute.For<IUserRepository>();
            users.GetByIdAsync(Member.Id, Arg.Any<CancellationToken>()).Returns(Member);
            return users;
        }

        private ICurrentIdentityContext Current()
        {
            var current = Substitute.For<ICurrentIdentityContext>();
            current.UserId.Returns(Member.Id);
            current.SessionId.Returns(Session);
            current.IsAuthenticated.Returns(true);
            return current;
        }

        private IIdentityPolicyProvider Policies()
        {
            var policies = Substitute.For<IIdentityPolicyProvider>();
            policies.Current.Returns(new IdentityPolicySet
            {
                Otp = OtpPolicy.Create(TimeSpan.FromMinutes(10), 5, 3, TimeSpan.FromSeconds(60)),
                Lockout = LockoutPolicy.Default,
                PasswordHistory = PasswordHistoryPolicy.Default,
                RefreshTokenLifetime = TimeSpan.FromDays(30),
                AbsoluteSessionLifetime = TimeSpan.FromDays(90),
                IncludeFeaturesInAccessToken = false,
                MaxDevicesPerUser = 10,
                MaxRecoveryRequestsPerWindow = 5,
                RecoveryThrottleWindow = TimeSpan.FromMinutes(60),
                StepUpGrantLifetime = TimeSpan.FromMinutes(10),
                AccountDeletionWait = Wait
            });
            return policies;
        }
    }

    private sealed class RecordingMailer(Func<bool> saved) : IAccountDeletionMailer
    {
        public List<AccountDeletionNotice> Sent { get; } = [];

        /// <summary>Whether the request had been saved when each notice went.</summary>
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
