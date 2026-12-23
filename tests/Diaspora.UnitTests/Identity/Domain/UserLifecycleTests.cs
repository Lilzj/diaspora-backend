using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Events;
using Diaspora.Domain.Identity.Trust;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.ValueObjects;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Domain;

public class UserLifecycleTests
{
    [Fact]
    public void A_limited_access_member_can_request_verification()
    {
        var user = IdentityTestData.LimitedAccessUser();

        var result = user.RequestVerification(IdentityTestData.Now);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.VerificationPending);
        user.DomainEvents.Should().Contain(e => e is UserVerificationRequestedDomainEvent);
    }

    [Fact]
    public void Verification_cannot_be_requested_twice()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.RequestVerification(IdentityTestData.Now);

        var second = user.RequestVerification(IdentityTestData.Now);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Identity.User.VerificationAlreadyRequested");
    }

    /// <summary>
    /// The architectural boundary: whatever Identity does to an account, and in whatever order, it stops short
    /// of Verified, and leaves nobody waiting to become so, until Trust has said yes.
    /// </summary>
    [Fact]
    public void Identity_cannot_grant_verification_without_the_trust_engine()
    {
        Action<User>[] everythingIdentityDoes =
        [
            user => user.BeginPhoneVerification(IdentityTestData.Now),
            user => user.ConfirmPhoneVerified(IdentityTestData.Now),
            user => user.RequestVerification(IdentityTestData.Now),
            user => user.Suspend("Reported by three members", null, IdentityTestData.Now),
            user => user.Lock("Suspected credential theft", IdentityTestData.Now),
            user => user.Reinstate(IdentityTestData.Now, AccessStateChangeReason.ModerationReinstatement),
            user => user.Disable("Closed on request", IdentityTestData.Now),
            user => user.Reactivate(IdentityTestData.Now)
        ];

        var reached = new HashSet<(AccessState Now, AccessState? Afterwards)>();
        var untried = new Queue<Action<User>[]>([[]]);

        while (untried.TryDequeue(out var steps))
        {
            var user = IdentityTestData.RegisterUser();
            Array.ForEach(steps, step => step(user));

            if (reached.Add((user.AccessState, user.PreviousAccessState)))
            {
                Array.ForEach(everythingIdentityDoes, next => untried.Enqueue([.. steps, next]));
            }
        }

        reached.Select(account => account.Now).Distinct().Should().BeEquivalentTo(
            AccessState.All.Except([AccessState.VerificationUnderReview, AccessState.Verified]),
            "Trust alone reviews somebody and says yes to them, and Identity can do all the rest");
        reached.Should().NotContain(account => account.Afterwards == AccessState.Verified);
    }

    [Fact]
    public void A_granted_trust_decision_promotes_a_reviewed_member_to_verified()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.RequestVerification(IdentityTestData.Now);
        user.ApplyTrustDecision(
            TrustDecision.Create(TrustDecisionOutcome.UnderReview, IdentityTestData.Now), IdentityTestData.Now);

        var result = user.ApplyTrustDecision(
            TrustDecision.Create(TrustDecisionOutcome.Granted, IdentityTestData.Now), IdentityTestData.Now);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.Verified);
    }

    [Fact]
    public void A_grant_straight_from_the_queue_still_verifies_the_member()
    {
        // The console approves without assigning first, so no UnderReview decision is
        // ever sent. Before 7 Oct 2026 this grant was refused and the member stayed on
        // VerificationPending with an approved verification.
        var user = IdentityTestData.LimitedAccessUser();
        user.RequestVerification(IdentityTestData.Now);

        var result = user.ApplyTrustDecision(
            TrustDecision.Create(TrustDecisionOutcome.Granted, IdentityTestData.Now), IdentityTestData.Now);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.Verified);
    }

    [Fact]
    public void A_repeated_grant_is_accepted_and_changes_nothing()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.RequestVerification(IdentityTestData.Now);
        user.ApplyTrustDecision(
            TrustDecision.Create(TrustDecisionOutcome.Granted, IdentityTestData.Now), IdentityTestData.Now);
        user.ClearDomainEvents();

        var again = user.ApplyTrustDecision(
            TrustDecision.Create(TrustDecisionOutcome.Granted, IdentityTestData.Now), IdentityTestData.Now);

        again.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.Verified);
        user.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_rejected_trust_decision_returns_the_member_to_limited_access()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.RequestVerification(IdentityTestData.Now);

        var result = user.ApplyTrustDecision(
            TrustDecision.Create(TrustDecisionOutcome.Rejected, IdentityTestData.Now, "Documents unreadable"),
            IdentityTestData.Now);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.LimitedAccess);
        user.StatusReason.Should().Be("Documents unreadable");
    }

    [Fact]
    public void The_trust_engine_can_revoke_verification()
    {
        var user = IdentityTestData.VerifiedUser();

        var result = user.ApplyTrustDecision(
            TrustDecision.Create(TrustDecisionOutcome.Revoked, IdentityTestData.Now), IdentityTestData.Now);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.LimitedAccess);
    }

    [Fact]
    public void Suspension_records_the_reason_and_the_end_date()
    {
        var user = IdentityTestData.LimitedAccessUser();
        var until = IdentityTestData.Now.AddDays(7);

        var result = user.Suspend("Repeated marketplace violations", until, IdentityTestData.Now);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.Suspended);
        user.AccountStatus.Should().Be(AccountStatus.Suspended);
        user.SuspendedUntil.Should().Be(until);
        user.StatusReason.Should().Be("Repeated marketplace violations");
    }

    [Fact]
    public void Reinstatement_restores_the_rung_the_member_was_on()
    {
        // A verified member who is suspended and reinstated must come back verified,
        // not demoted to limited access.
        var user = IdentityTestData.VerifiedUser();
        user.Suspend("Under review", null, IdentityTestData.Now);

        var result = user.Reinstate(IdentityTestData.Now, AccessStateChangeReason.ModerationReinstatement);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.Verified);
        user.SuspendedUntil.Should().BeNull();
        user.StatusReason.Should().BeNull();
    }

    [Fact]
    public void Chained_restrictions_do_not_overwrite_the_original_rung()
    {
        var user = IdentityTestData.VerifiedUser();
        user.Suspend("First", null, IdentityTestData.Now);
        user.Lock("Then locked", IdentityTestData.Now);

        user.Reinstate(IdentityTestData.Now, AccessStateChangeReason.AccountRecovery);

        user.AccessState.Should().Be(AccessState.Verified,
            "the remembered state should still be the pre-restriction one");
    }

    public static TheoryData<AccessStateChangeReason> EveryReason => [.. Enum.GetValues<AccessStateChangeReason>()];

    [Theory]
    [MemberData(nameof(EveryReason))]
    public void Only_a_decision_to_lift_it_ends_a_restriction(AccessStateChangeReason reason)
    {
        var user = IdentityTestData.VerifiedUser();
        user.Suspend("Repeated marketplace violations", null, IdentityTestData.Now);

        var result = user.Reinstate(IdentityTestData.Now, reason);

        var lifts = reason is AccessStateChangeReason.ModerationReinstatement
            or AccessStateChangeReason.AccountRecovery
            or AccessStateChangeReason.AccountReactivated;

        result.IsSuccess.Should().Be(lifts);
        user.AccessState.Should().Be(lifts ? AccessState.Verified : AccessState.Suspended);
        user.StatusReason.Should().Be(lifts ? null : "Repeated marketplace violations");
    }

    [Fact]
    public void Confirming_a_phone_number_does_not_unlock_an_account()
    {
        var user = IdentityTestData.RegisterUser();
        user.BeginPhoneVerification(IdentityTestData.Now);
        user.Lock("Suspected credential theft", IdentityTestData.Now);

        var result = user.ConfirmPhoneVerified(IdentityTestData.Now);

        result.Error.Should().Be(UserErrors.AccountLocked);
        user.AccessState.Should().Be(AccessState.Locked);
        user.IsPhoneVerified.Should().BeFalse();
    }

    [Fact]
    public void Confirming_a_phone_number_does_not_reopen_an_account()
    {
        var user = IdentityTestData.RegisterUser();
        user.BeginPhoneVerification(IdentityTestData.Now);
        user.Disable("Closed on request", IdentityTestData.Now);

        var result = user.ConfirmPhoneVerified(IdentityTestData.Now);

        result.Error.Should().Be(UserErrors.AccountDisabled);
        user.AccessState.Should().Be(AccessState.Disabled);
        user.IsPhoneVerified.Should().BeFalse();
    }

    [Fact]
    public void A_hard_lock_rotates_the_security_stamp()
    {
        var user = IdentityTestData.LimitedAccessUser();
        var before = user.Security.SecurityStamp;

        user.Lock("Suspected credential theft", IdentityTestData.Now);

        user.AccessState.Should().Be(AccessState.Locked);
        user.Security.SecurityStamp.Should().BeGreaterThan(before);
        user.DomainEvents.Should().Contain(e => e is UserAccountLockedDomainEvent);
    }

    [Fact]
    public void Disabling_an_account_rotates_the_security_stamp()
    {
        var user = IdentityTestData.LimitedAccessUser();
        var before = user.Security.SecurityStamp;

        user.Disable("Closed on request", IdentityTestData.Now);

        user.AccessState.Should().Be(AccessState.Disabled);
        user.AccountStatus.Should().Be(AccountStatus.Disabled);
        user.Security.SecurityStamp.Should().BeGreaterThan(before);
    }

    [Fact]
    public void Reactivation_re_enters_at_limited_access()
    {
        // Trust has to be re-earned; a reopened account does not resume as verified.
        var user = IdentityTestData.VerifiedUser();
        user.Disable("Closed on request", IdentityTestData.Now);

        var result = user.Reactivate(IdentityTestData.Now);

        result.IsSuccess.Should().BeTrue();
        user.AccessState.Should().Be(AccessState.LimitedAccess);
    }

    [Fact]
    public void Reinstating_an_unrestricted_account_is_refused()
    {
        var user = IdentityTestData.LimitedAccessUser();

        var result = user.Reinstate(IdentityTestData.Now, AccessStateChangeReason.ModerationReinstatement);

        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Updating_the_profile_reports_only_the_fields_that_changed()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.UpdateProfile(
            FullName.Create("Amara N. Okafor"),
            user.Nationality,
            user.CountryOfResidence,
            user.PreferredLanguage,
            user.PreferredTimeZone,
            IdentityTestData.Now);

        var updated = user.DomainEvents.OfType<UserProfileUpdatedDomainEvent>().Single();
        updated.ChangedFields.Should().ContainSingle().Which.Should().Be("FullName");
    }

    [Fact]
    public void An_unchanged_profile_raises_no_event()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.UpdateProfile(
            user.FullName,
            user.Nationality,
            user.CountryOfResidence,
            user.PreferredLanguage,
            user.PreferredTimeZone,
            IdentityTestData.Now);

        user.DomainEvents.Should().BeEmpty();
    }
}
