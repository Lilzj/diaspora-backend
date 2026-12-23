using System.Globalization;
using Diaspora.Application.Exceptions;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Commands.PhoneChange;
using Diaspora.Application.Identity.Models;
using Diaspora.Application.Identity.Services;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Events;
using Diaspora.Domain.Identity.Policies;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Sessions;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.ValueObjects;
using Diaspora.Domain.Identity.Verification;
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
/// Changing the phone number — 20 Dec 2026. Both handlers run over the real OTP service, with an
/// in-memory store and a transport that records what it was asked to send, so every refusal here is
/// the service's own answer rather than one a substitute was told to give. The aggregate's rule is
/// at the end. The routes are exercised end to end in the integration suite.
/// </summary>
public sealed class PhoneChangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private const string OldNumber = "+447700900123";
    private const string MemberEmail = "amara@example.com";

    // Two numbers that mask alike, so the answer for a taken one can be compared whole with the
    // answer for a free one.
    private const string FreeNumber = "+447700900456";
    private const string TakenNumber = "+447711100456";
    private const string MaskedNewNumber = "+44******0456";

    private const string SentCode = "482913";

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_wrong_password_is_refused_and_nothing_is_issued_sent_or_emailed()
    {
        var harness = new Harness();

        var result = await harness.RequestAsync(FreeNumber, password: "Not-The-Password-1");

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(UserErrors.IncorrectCurrentPassword);
        harness.Challenges.All.Should().BeEmpty();
        harness.Texts.Sent.Should().BeEmpty();
        harness.Mailer.Sent.Should().BeEmpty();
        harness.SecurityEvents.Written.Should().ContainSingle()
            .Which.Type.Should().Be(SecurityEventType.LoginFailed);
        await harness.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Once_the_attempts_are_spent_the_password_is_not_even_read()
    {
        var harness = new Harness();
        harness.Limiter
            .AcquireAsync(
                Arg.Is<string>(key => key == $"phone-change-attempts:{harness.Member.Id.Value:N}"),
                Arg.Is(5),
                Arg.Is(TimeSpan.FromMinutes(15)),
                Arg.Any<CancellationToken>())
            .Returns(RateLimitLease.Denied(TimeSpan.FromSeconds(42)));

        var ask = () => harness.RequestAsync(FreeNumber);

        // Thrown, so the middleware sends Retry-After and the app can count down.
        var refusal = await ask.Should().ThrowAsync<RateLimitException>();
        refusal.Which.RetryAfterSeconds.Should().Be(42);
        harness.Hasher.DidNotReceiveWithAnyArgs().Verify(default!, default!);
        harness.Challenges.All.Should().BeEmpty();
        harness.Texts.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task The_number_already_on_the_account_is_refused_however_it_is_written()
    {
        var harness = new Harness();

        var result = await harness.RequestAsync("+44 7700-900123");

        result.Error.Should().Be(UserErrors.PhoneChangeSameNumber);
        result.Error.Description.Should().Be("That is already the phone number on your account.");
        harness.Challenges.All.Should().BeEmpty();
        harness.Texts.Sent.Should().BeEmpty();
        harness.Mailer.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task A_free_number_is_sent_a_change_code_and_the_account_is_told_with_the_number_masked()
    {
        var harness = new Harness();

        var result = await harness.RequestAsync(FreeNumber);

        result.IsSuccess.Should().BeTrue();
        result.Value.PhoneNumber.Should().Be(MaskedNewNumber);
        result.Value.Purpose.Should().Be("PhoneChange");
        result.Value.ExpiresAt.Should().Be(Now.AddMinutes(10));
        result.Value.AttemptsRemaining.Should().Be(5);

        var challenge = harness.Challenges.All.Should().ContainSingle().Subject;
        challenge.Purpose.Should().Be(OtpPurpose.PhoneChange);
        challenge.UserId.Should().Be(harness.Member.Id);
        challenge.PhoneNumber.Value.Should().Be(FreeNumber);

        var text = harness.Texts.Sent.Should().ContainSingle().Subject;
        text.PhoneNumber.Should().Be(FreeNumber, "the code proves the new number, so it goes to no other");
        text.Purpose.Should().Be(OtpPurpose.PhoneChange);

        var notice = harness.Mailer.Sent.Should().ContainSingle().Subject;
        notice.Address.Should().Be(MemberEmail);
        notice.Stage.Should().Be(PhoneChangeNoticeStage.Requested);
        notice.MaskedNewNumber.Should().Be(MaskedNewNumber);
        notice.CodeExpiresAt.Should().Be(Now.AddMinutes(10));

        harness.SecurityEvents.Written.Should().ContainSingle()
            .Which.Type.Should().Be(SecurityEventType.PhoneChangeRequested);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber, "nothing changes until the code is entered");
    }

    [Fact]
    public async Task A_number_another_account_holds_gets_the_same_answer_and_no_code()
    {
        var free = new Harness();
        var taken = new Harness();
        taken.TakenNumbers.Add(TakenNumber);

        var freeAnswer = await free.RequestAsync(FreeNumber);
        var takenAnswer = await taken.RequestAsync(TakenNumber);

        takenAnswer.IsSuccess.Should().BeTrue("a refusal would say the number is registered");
        takenAnswer.Value.Should().BeEquivalentTo(freeAnswer.Value);

        taken.Texts.Sent.Should().BeEmpty("no code goes to a number another account holds");
        free.Texts.Sent.Should().ContainSingle();

        // Everything else is what a real code costs: a stored challenge, the same notice, the same event.
        taken.Challenges.All.Should().ContainSingle().Which.PhoneNumber.Value.Should().Be(TakenNumber);
        taken.Mailer.Sent.Should().BeEquivalentTo(free.Mailer.Sent);
        taken.SecurityEvents.Written.Select(written => (written.Type, written.Description))
            .Should().Equal(free.SecurityEvents.Written.Select(written => (written.Type, written.Description)));
    }

    [Fact]
    public async Task A_taken_number_spends_the_hourly_allowance_as_a_free_one_does()
    {
        // Otherwise the sixth request in an hour would say which of the first five were free.
        var harness = new Harness();
        harness.TakenNumbers.Add(TakenNumber);

        for (var request = 0; request < 5; request++)
        {
            (await harness.RequestAsync(TakenNumber)).IsSuccess.Should().BeTrue();
        }

        var sixth = await harness.RequestAsync(FreeNumber);

        sixth.Error.Should().Be(OtpErrors.ResendLimitReached);
        harness.Texts.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task A_taken_number_retires_the_code_already_sent_as_a_free_one_would()
    {
        // Otherwise a member holding one free number could learn about another: ask for theirs, then
        // for the other, and see whether their own code still worked.
        var harness = new Harness();
        harness.TakenNumbers.Add(TakenNumber);
        harness.Codes.Next(SentCode);

        await harness.RequestAsync(FreeNumber);
        await harness.RequestAsync(TakenNumber);

        harness.Challenges.All[0].Status.Should().Be(OtpChallengeStatus.Superseded);
        (await harness.ConfirmAsync(FreeNumber, SentCode)).Error.Should().Be(OtpErrors.NotFound);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
    }

    [Fact]
    public async Task A_deployment_that_cannot_text_refuses_a_taken_number_as_it_refuses_a_free_one()
    {
        var free = new Harness();
        free.Texts.CannotSend();
        var taken = new Harness();
        taken.Texts.CannotSend();
        taken.TakenNumbers.Add(TakenNumber);

        var freeAnswer = await free.RequestAsync(FreeNumber);
        var takenAnswer = await taken.RequestAsync(TakenNumber);

        freeAnswer.Error.Code.Should().Be("Identity.Otp.DeliveryFailed");
        takenAnswer.Error.Should().Be(freeAnswer.Error);
    }

    [Fact]
    public async Task A_member_with_no_confirmed_email_is_sent_the_code_and_no_notice()
    {
        var harness = new Harness(emailConfirmed: false);

        var result = await harness.RequestAsync(FreeNumber);

        result.IsSuccess.Should().BeTrue();
        harness.Texts.Sent.Should().ContainSingle();
        harness.Mailer.Sent.Should().BeEmpty("an address nobody proved may not be the member's");
    }

    // ── Confirming ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_code_sent_to_the_new_number_changes_and_verifies_it_and_the_account_is_told()
    {
        var harness = new Harness();
        harness.Codes.Next(SentCode);
        await harness.RequestAsync(FreeNumber);
        harness.Clock.Advance(TimeSpan.FromMinutes(2));

        var result = await harness.ConfirmAsync(FreeNumber, $" {SentCode} ");

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(new PhoneIdentityResponse
        {
            PhoneNumber = MaskedNewNumber,
            IsVerified = true,
            VerifiedAt = Now.AddMinutes(2)
        });

        harness.Member.PhoneNumber.Value.Should().Be(FreeNumber);
        harness.Member.IsPhoneVerified.Should().BeTrue();
        harness.Member.DomainEvents.OfType<UserPhoneVerifiedDomainEvent>().Should().ContainSingle()
            .Which.PhoneNumber.Should().Be(FreeNumber);

        var completed = harness.Mailer.Sent.Should().HaveCount(2).And.Subject.Last();
        completed.Stage.Should().Be(PhoneChangeNoticeStage.Completed);
        completed.Address.Should().Be(MemberEmail);
        completed.MaskedNewNumber.Should().Be(MaskedNewNumber);

        harness.SecurityEvents.Written.Should().Contain(written => written.Type == SecurityEventType.PhoneChanged);
        await harness.Revocation.Received(1).RevokeAllExceptAsync(
            harness.Member.Id, harness.Session, SessionRevocationReason.PhoneChanged,
            Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_wrong_code_changes_nothing_and_costs_an_attempt()
    {
        var harness = new Harness();
        harness.Codes.Next(SentCode);
        await harness.RequestAsync(FreeNumber);
        harness.UnitOfWork.ClearReceivedCalls();

        var result = await harness.ConfirmAsync(FreeNumber, "000000");

        result.Error.Should().Be(OtpErrors.IncorrectCode);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
        harness.Challenges.All.Single().AttemptsRemaining.Should().Be(4);
        await harness.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        harness.SecurityEvents.Written.Should().Contain(written => written.Type == SecurityEventType.OtpVerificationFailed);
        await NothingWasSignedOut(harness);
    }

    [Fact]
    public async Task An_expired_code_changes_nothing()
    {
        var harness = new Harness();
        harness.Codes.Next(SentCode);
        await harness.RequestAsync(FreeNumber);
        harness.Clock.Advance(TimeSpan.FromMinutes(10));

        var result = await harness.ConfirmAsync(FreeNumber, SentCode);

        result.Error.Should().Be(OtpErrors.Expired);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
        await NothingWasSignedOut(harness);
    }

    [Fact]
    public async Task A_code_sent_for_another_purpose_does_not_confirm_a_change()
    {
        // A step-up code to the member's own phone, then a change code to the new number.
        var harness = new Harness();
        harness.Codes.Next("111111", SentCode);
        (await harness.Otp.IssueAsync(harness.Member, OtpPurpose.StepUpAuthentication)).IsSuccess.Should().BeTrue();
        await harness.RequestAsync(FreeNumber);

        var result = await harness.ConfirmAsync(FreeNumber, "111111");

        result.Error.Should().Be(OtpErrors.IncorrectCode);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
    }

    [Fact]
    public async Task With_no_change_asked_for_a_code_for_another_purpose_finds_nothing()
    {
        var harness = new Harness();
        harness.Codes.Next("111111");
        (await harness.Otp.IssueAsync(harness.Member, OtpPurpose.StepUpAuthentication)).IsSuccess.Should().BeTrue();

        var result = await harness.ConfirmAsync(FreeNumber, "111111");

        result.Error.Should().Be(OtpErrors.NotFound);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
    }

    [Fact]
    public async Task Another_members_code_confirms_nothing_for_either_of_them()
    {
        var harness = new Harness();
        var other = harness.AddMember("+447700900999");
        harness.Codes.Next(SentCode);

        harness.Caller = other;
        await harness.RequestAsync(FreeNumber);

        harness.Caller = harness.Member;
        var result = await harness.ConfirmAsync(FreeNumber, SentCode);

        result.Error.Should().Be(OtpErrors.NotFound);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
        other.PhoneNumber.Value.Should().Be("+447700900999");
        harness.Challenges.All.Single().AttemptsRemaining.Should().Be(5, "another member's code is never compared");
    }

    [Fact]
    public async Task A_code_typed_with_another_number_is_not_compared_and_costs_nothing()
    {
        var harness = new Harness();
        harness.Codes.Next(SentCode);
        await harness.RequestAsync(FreeNumber);

        var result = await harness.ConfirmAsync("+447700900789", SentCode);

        result.Error.Should().Be(OtpErrors.NotFound);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);

        var challenge = harness.Challenges.All.Single();
        challenge.Status.Should().Be(OtpChallengeStatus.Pending);
        challenge.AttemptsRemaining.Should().Be(5);
    }

    [Fact]
    public async Task A_number_taken_after_the_code_was_sent_is_refused_and_the_code_is_spent()
    {
        var harness = new Harness();
        harness.Codes.Next(SentCode);
        await harness.RequestAsync(FreeNumber);

        // Another account registers the number before the code is entered.
        harness.TakenNumbers.Add(FreeNumber);

        var result = await harness.ConfirmAsync(FreeNumber, SentCode);

        result.Error.Should().Be(UserErrors.PhoneAlreadyRegistered);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
        harness.Challenges.All.Single().Status.Should().Be(
            OtpChallengeStatus.Verified, "a right answer must not be presentable twice");
        harness.Mailer.Sent.Should().NotContain(notice => notice.Stage == PhoneChangeNoticeStage.Completed);
        await NothingWasSignedOut(harness);
    }

    /// <summary>
    /// Whoever had it deleted their account while they were suspended (owner's decision 6). Asking for the code says
    /// nothing of that, as it says nothing of a number that another account has; whoever then reads the code out of
    /// their messages has the phone, and is told.
    /// </summary>
    [Fact]
    public async Task A_number_nobody_may_open_an_account_with_yet_is_refused_and_the_code_is_spent()
    {
        var harness = new Harness();
        harness.Codes.Next(SentCode);
        harness.HeldNumbers.Add(FreeNumber);

        (await harness.RequestAsync(FreeNumber)).IsSuccess.Should().BeTrue();
        harness.Texts.Sent.Should().ContainSingle();

        var result = await harness.ConfirmAsync(FreeNumber, SentCode);

        result.Error.Should().Be(UserErrors.PhoneNotAccepted);
        harness.Member.PhoneNumber.Value.Should().Be(OldNumber);
        harness.Challenges.All.Single().Status.Should().Be(OtpChallengeStatus.Verified);
        harness.Mailer.Sent.Should().NotContain(notice => notice.Stage == PhoneChangeNoticeStage.Completed);
        await NothingWasSignedOut(harness);
    }

    [Fact]
    public async Task Confirming_the_number_already_on_the_account_is_refused_without_reading_a_code()
    {
        var harness = new Harness();

        var result = await harness.ConfirmAsync(OldNumber, "000000");

        result.Error.Should().Be(UserErrors.PhoneChangeSameNumber);
        await NothingWasSignedOut(harness);
    }

    [Fact]
    public async Task A_change_retires_every_code_sent_to_the_old_number()
    {
        var harness = new Harness();
        harness.Codes.Next("111111", SentCode);
        var stepUp = (await harness.Otp.IssueAsync(harness.Member, OtpPurpose.StepUpAuthentication)).Value;

        await harness.RequestAsync(FreeNumber);
        (await harness.ConfirmAsync(FreeNumber, SentCode)).IsSuccess.Should().BeTrue();

        stepUp.Status.Should().Be(OtpChallengeStatus.Superseded);

        // And the next code asked for goes to the new number.
        (await harness.Otp.IssueAsync(harness.Member, OtpPurpose.StepUpAuthentication)).IsSuccess.Should().BeTrue();
        harness.Texts.Sent[^1].PhoneNumber.Should().Be(FreeNumber);
    }

    [Fact]
    public async Task A_member_with_no_confirmed_email_is_changed_without_a_notice()
    {
        var harness = new Harness(emailConfirmed: false);
        harness.Codes.Next(SentCode);
        await harness.RequestAsync(FreeNumber);

        (await harness.ConfirmAsync(FreeNumber, SentCode)).IsSuccess.Should().BeTrue();

        harness.Member.PhoneNumber.Value.Should().Be(FreeNumber);
        harness.Mailer.Sent.Should().BeEmpty();
    }

    // ── The rules on the wire ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("07700900456")]
    [InlineData("+44 not a number")]
    [InlineData("")]
    public void A_request_needs_an_international_number(string number)
    {
        var validator = new RequestPhoneChangeCommandValidator(new KeyMessages());

        validator.Validate(new RequestPhoneChangeCommand { PhoneNumber = number, CurrentPassword = "x" })
            .IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("12345a")]
    [InlineData("")]
    public void A_confirmation_needs_a_six_digit_code(string code)
    {
        var validator = new ConfirmPhoneChangeCommandValidator(new KeyMessages());

        validator.Validate(new ConfirmPhoneChangeCommand { PhoneNumber = FreeNumber, Code = code })
            .IsValid.Should().BeFalse();
    }

    // ── The aggregate ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Changing_moves_the_number_marks_it_verified_and_announces_both()
    {
        var user = Member();

        var result = user.ChangePhoneNumber(PhoneNumber.Create(FreeNumber), Now.AddHours(1));

        result.IsSuccess.Should().BeTrue();
        user.PhoneNumber.Value.Should().Be(FreeNumber);
        user.Security.PhoneVerifiedAt.Should().Be(Now.AddHours(1));
        user.DomainEvents.OfType<UserPhoneVerifiedDomainEvent>().Should().ContainSingle()
            .Which.PhoneNumber.Should().Be(FreeNumber);
        user.DomainEvents.OfType<UserProfileUpdatedDomainEvent>().Should().ContainSingle()
            .Which.ChangedFields.Should().Contain("PhoneNumber");
    }

    [Fact]
    public void Changing_to_the_number_already_on_the_account_is_refused()
    {
        var user = Member();

        user.ChangePhoneNumber(PhoneNumber.Create(OldNumber), Now).Error.Should().Be(UserErrors.PhoneChangeSameNumber);
        user.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Changing_keeps_the_security_stamp_and_the_access_state()
    {
        // The session that confirmed survives; a rotated stamp would sign it out with the rest.
        var user = Member();
        var stamp = user.Security.SecurityStamp;
        var state = user.AccessState;

        user.ChangePhoneNumber(PhoneNumber.Create(FreeNumber), Now);

        user.Security.SecurityStamp.Should().Be(stamp);
        user.AccessState.Should().Be(state);
    }

    [Fact]
    public void Changing_does_not_lift_a_pause_on_signing_in()
    {
        // Registration's verification starts the sign-in counters afresh; a change must not, or
        // changing the number would end a pause somebody guessing the password had earned.
        var user = Member();
        for (var attempt = 0; attempt < LockoutPolicy.Default.MaxFailedAttempts; attempt++)
        {
            user.RecordFailedLogin(Now, LockoutPolicy.Default);
        }

        user.Security.IsLockedOut(Now).Should().BeTrue();

        user.ChangePhoneNumber(PhoneNumber.Create(FreeNumber), Now);

        user.Security.IsLockedOut(Now).Should().BeTrue();
        user.Security.FailedLoginAttempts.Should().Be(LockoutPolicy.Default.MaxFailedAttempts);
    }

    // ── Fixtures ─────────────────────────────────────────────────────────────────────────────

    private static async Task NothingWasSignedOut(Harness harness)
    {
        await harness.Revocation.DidNotReceiveWithAnyArgs()
            .RevokeAllExceptAsync(default!, default!, default, default, default);
        await harness.Revocation.DidNotReceiveWithAnyArgs()
            .RevokeAllAsync(default!, default, default, default);
    }

    /// <summary>A member past registration with a confirmed address, holding <see cref="OldNumber"/>.</summary>
    private static User Member(string phone = OldNumber, bool emailConfirmed = true)
    {
        var user = IdentityTestData.RegisterUser(phone: phone, now: Now);
        user.BeginPhoneVerification(Now);
        user.ConfirmPhoneVerified(Now);

        var address = EmailAddress.Create(MemberEmail);
        user.SetEmail(address, Now);

        if (emailConfirmed)
        {
            user.ConfirmEmailVerified(address, Now);
        }

        user.ClearDomainEvents();
        return user;
    }

    private sealed class Harness
    {
        private readonly Dictionary<UserId, User> _members = [];

        public Harness(bool emailConfirmed = true)
        {
            Member = PhoneChangeTests.Member(emailConfirmed: emailConfirmed);
            _members[Member.Id] = Member;
            Caller = Member;

            Limiter.AcquireAsync(default!, default, default, default)
                .ReturnsForAnyArgs(RateLimitLease.Allowed(4));

            Hasher.Verify(default!, default!).ReturnsForAnyArgs(call =>
                call.ArgAt<string>(1) == IdentityTestData.ValidPassword
                    ? PasswordVerificationOutcome.Succeeded
                    : PasswordVerificationOutcome.Failed);

            Revocation.RevokeAllExceptAsync(default!, default!, default, default, default)
                .ReturnsForAnyArgs(2);
        }

        public User Member { get; }

        /// <summary>Whoever the request's session belongs to.</summary>
        public User Caller { get; set; }

        public SessionId Session { get; } = SessionId.New();

        public FakeClock Clock { get; } = new(Now);

        public InMemoryOtpChallenges Challenges { get; } = new();

        public ScriptedCodes Codes { get; } = new();

        public RecordingTexts Texts { get; } = new();

        public RecordingMailer Mailer { get; } = new();

        public RecordingSecurityEvents SecurityEvents { get; } = new();

        /// <summary>Numbers other accounts hold, besides the members' own.</summary>
        public HashSet<string> TakenNumbers { get; } = new(StringComparer.Ordinal);

        /// <summary>Numbers of people who may not come back yet.</summary>
        public HashSet<string> HeldNumbers { get; } = new(StringComparer.Ordinal);

        public ISubjectRateLimiter Limiter { get; } = Substitute.For<ISubjectRateLimiter>();

        public IPasswordHasher Hasher { get; } = Substitute.For<IPasswordHasher>();

        public IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

        public ISessionRevocationService Revocation { get; } = Substitute.For<ISessionRevocationService>();

        public OtpChallengeService Otp => new(
            Challenges, Codes, Texts, Policies(), Clock, NullLogger<OtpChallengeService>.Instance);

        public User AddMember(string phone)
        {
            var member = PhoneChangeTests.Member(phone);
            _members[member.Id] = member;
            return member;
        }

        public Task<Result<OtpChallengeResponse>> RequestAsync(
            string number, string password = IdentityTestData.ValidPassword) =>
            new RequestPhoneChangeCommandHandler(
                    Users(), Current(), Hasher, Otp, Mailer, Limiter, SecurityEvents, Policies(), UnitOfWork, Clock,
                    NullLogger<RequestPhoneChangeCommandHandler>.Instance)
                .Handle(new RequestPhoneChangeCommand { PhoneNumber = number, CurrentPassword = password },
                    CancellationToken.None);

        public Task<Result<PhoneIdentityResponse>> ConfirmAsync(string number, string code) =>
            new ConfirmPhoneChangeCommandHandler(
                    Users(), Banned(), Current(), Otp, Mailer, Revocation, SecurityEvents, UnitOfWork, Clock,
                    NullLogger<ConfirmPhoneChangeCommandHandler>.Instance)
                .Handle(new ConfirmPhoneChangeCommand { PhoneNumber = number, Code = code }, CancellationToken.None);

        private IUserRepository Users()
        {
            var users = Substitute.For<IUserRepository>();

            users.GetByIdAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
                .Returns(call => Task.FromResult(_members.GetValueOrDefault(call.Arg<UserId>())));

            users.ExistsByPhoneNumberAsync(Arg.Any<PhoneNumber>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var number = call.Arg<PhoneNumber>();
                    return Task.FromResult(
                        TakenNumbers.Contains(number.Value) || _members.Values.Any(member => member.PhoneNumber == number));
                });

            return users;
        }

        private BannedContactCheck Banned()
        {
            var fingerprints = Substitute.For<IContactFingerprinter>();
            fingerprints.Of(Arg.Any<PhoneNumber>()).Returns(call => $"code of {call.Arg<PhoneNumber>().Value}");

            var contacts = Substitute.For<IBannedContacts>();
            contacts.HoldsAsync(Arg.Any<string>(), DateOnly.FromDateTime(Now.UtcDateTime), Arg.Any<CancellationToken>())
                .Returns(call => HeldNumbers.Any(number => call.Arg<string>() == $"code of {number}"));

            return new BannedContactCheck(contacts, fingerprints, Clock);
        }

        private ICurrentIdentityContext Current()
        {
            var current = Substitute.For<ICurrentIdentityContext>();
            current.UserId.Returns(_ => Caller.Id);
            current.SessionId.Returns(Session);
            current.IsAuthenticated.Returns(true);
            return current;
        }

        private static IIdentityPolicyProvider Policies()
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
                StepUpGrantLifetime = TimeSpan.FromMinutes(10)
            });
            return policies;
        }
    }

    /// <summary>The store, in a list. The latest challenge is the newest issued, the last added on a tie.</summary>
    private sealed class InMemoryOtpChallenges : IOtpChallengeRepository
    {
        private readonly List<OtpChallenge> _all = [];

        public List<OtpChallenge> All => _all;

        public Task<OtpChallenge?> GetByIdAsync(OtpChallengeId challengeId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_all.FirstOrDefault(challenge => challenge.Id == challengeId));

        public Task<OtpChallenge?> GetLatestAsync(
            UserId userId, OtpPurpose purpose, CancellationToken cancellationToken = default) =>
            Task.FromResult(Enumerable.Reverse(_all)
                .Where(challenge => challenge.UserId == userId && challenge.Purpose == purpose)
                .MaxBy(challenge => challenge.IssuedAt));

        public Task<IReadOnlyList<OtpChallenge>> ListPendingAsync(
            UserId userId, OtpPurpose purpose, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OtpChallenge>>(_all
                .Where(challenge => challenge.UserId == userId
                                    && challenge.Purpose == purpose
                                    && challenge.Status == OtpChallengeStatus.Pending)
                .ToList());

        public Task<int> CountIssuedSinceAsync(
            UserId userId, OtpPurpose purpose, DateTimeOffset since, CancellationToken cancellationToken = default) =>
            Task.FromResult(_all.Count(challenge =>
                challenge.UserId == userId && challenge.Purpose == purpose && challenge.IssuedAt >= since));

        public Task AddAsync(OtpChallenge challenge, CancellationToken cancellationToken = default)
        {
            _all.Add(challenge);
            return Task.CompletedTask;
        }

        public void Update(OtpChallenge challenge)
        {
        }
    }

    /// <summary>Hands out the codes a test names, then any others; hashes as the test data does.</summary>
    private sealed class ScriptedCodes : IOtpCodeGenerator
    {
        private readonly Queue<string> _next = new();
        private int _counter = 700000;

        public void Next(params string[] codes)
        {
            foreach (var code in codes)
            {
                _next.Enqueue(code);
            }
        }

        public string Generate() =>
            _next.Count > 0 ? _next.Dequeue() : (++_counter).ToString(CultureInfo.InvariantCulture);

        public SecretHash ComputeHash(string code) => IdentityTestData.Hash(code);
    }

    /// <summary>The SMS transport: records what it was asked to carry.</summary>
    private sealed class RecordingTexts : IOtpDeliveryService
    {
        private bool _canSend = true;

        public List<OtpDeliveryRequest> Sent { get; } = [];

        /// <summary>A deployment with no transport: nothing is carried and nothing is claimed.</summary>
        public void CannotSend() => _canSend = false;

        public Task<bool> SendAsync(OtpDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            if (!_canSend) return Task.FromResult(false);

            Sent.Add(request);
            return Task.FromResult(true);
        }

        public OtpDeliveryChannel ChannelFor(OtpPurpose purpose) =>
            _canSend ? OtpDeliveryChannel.Sms : OtpDeliveryChannel.None;
    }

    private sealed class RecordingMailer : IPhoneChangeMailer
    {
        public List<PhoneChangeNotice> Sent { get; } = [];

        public bool IsConfigured => true;

        public Task<bool> SendNoticeAsync(PhoneChangeNotice notice, CancellationToken cancellationToken = default)
        {
            Sent.Add(notice);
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

    /// <summary>Answers every message with its key: the validators' rules, not their wording, are under test.</summary>
    private sealed class KeyMessages : ILocalizedMessageProvider
    {
        public string GetMessage(string key) => key;

        public string GetMessage(string key, params object[] arguments) => key;

        public string GetFor(string key, string? language) => key;
    }
}
