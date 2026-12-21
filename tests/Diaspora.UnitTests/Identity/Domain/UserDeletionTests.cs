using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Events;
using Diaspora.Domain.Identity.ValueObjects;
using Diaspora.SharedKernel.ValueObjects;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Domain;

/// <summary>
/// The wait between a member asking for their account to be deleted and its erasure, at the aggregate
/// (21 Dec 2026). The account disappears at once, signing in brings it back, and the erasure at the
/// end clears the date with everything else.
/// </summary>
public sealed class UserDeletionTests
{
    private static readonly DateTimeOffset Now = IdentityTestData.Now;
    private static readonly TimeSpan Wait = TimeSpan.FromDays(30);

    [Fact]
    public void Asking_starts_the_wait_and_hides_the_account()
    {
        var user = IdentityTestData.VerifiedUser();

        user.ScheduleDeletion(Now, Wait).IsSuccess.Should().BeTrue();

        user.DeletionScheduledFor.Should().Be(Now.AddDays(30));
        user.IsDeletionScheduled.Should().BeTrue();
        user.EnsureCanAuthenticate().Error.Should().Be(UserErrors.AccountDeletionScheduled);
    }

    [Fact]
    public void Asking_rotates_the_security_stamp_so_every_issued_token_stops_working()
    {
        var user = IdentityTestData.VerifiedUser();
        var before = user.Security.SecurityStamp;

        user.ScheduleDeletion(Now, Wait);

        user.Security.SecurityStamp.Should().NotBe(before);
    }

    [Fact]
    public void Asking_again_keeps_the_first_date()
    {
        // A second request is the same request. A date that moved later with each tap would put off
        // the erasure the member asked for.
        var user = IdentityTestData.VerifiedUser();
        user.ScheduleDeletion(Now, Wait);

        user.ScheduleDeletion(Now.AddDays(5), Wait).IsSuccess.Should().BeTrue();

        user.DeletionScheduledFor.Should().Be(Now.AddDays(30));
    }

    [Fact]
    public void The_account_is_due_only_once_the_wait_has_ended()
    {
        var user = IdentityTestData.VerifiedUser();
        user.ScheduleDeletion(Now, Wait);

        user.IsDeletionDue(Now.AddDays(29)).Should().BeFalse();
        user.IsDeletionDue(Now.AddDays(30)).Should().BeTrue();
        user.IsDeletionDue(Now.AddDays(31)).Should().BeTrue();
    }

    [Fact]
    public void An_account_with_nothing_scheduled_is_never_due()
    {
        IdentityTestData.VerifiedUser().IsDeletionDue(Now.AddYears(5)).Should().BeFalse();
    }

    [Fact]
    public void A_wait_of_nothing_is_refused_as_a_programming_error()
    {
        var user = IdentityTestData.VerifiedUser();

        var act = () => user.ScheduleDeletion(Now, TimeSpan.Zero);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Cancelling_brings_the_account_back()
    {
        var user = IdentityTestData.VerifiedUser();
        user.ScheduleDeletion(Now, Wait);

        user.CancelDeletion().IsSuccess.Should().BeTrue();

        user.DeletionScheduledFor.Should().BeNull();
        user.EnsureCanAuthenticate().IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Cancelling_when_nothing_is_waiting_changes_nothing_and_is_not_an_error()
    {
        var user = IdentityTestData.VerifiedUser();

        user.CancelDeletion().IsSuccess.Should().BeTrue();
        user.DeletionScheduledFor.Should().BeNull();
    }

    [Fact]
    public void Postponing_moves_the_erasure_and_keeps_the_account_hidden()
    {
        var user = IdentityTestData.VerifiedUser();
        user.ScheduleDeletion(Now, Wait);
        var until = Now.AddDays(37);

        user.PostponeDeletion(until).IsSuccess.Should().BeTrue();

        user.DeletionScheduledFor.Should().Be(until);
        user.EnsureCanAuthenticate().Error.Should().Be(UserErrors.AccountDeletionScheduled);
    }

    [Fact]
    public void Only_a_waiting_deletion_can_be_postponed()
    {
        var user = IdentityTestData.VerifiedUser();

        user.PostponeDeletion(Now.AddDays(7)).Error.Should().Be(UserErrors.AccountDeletionNotScheduled);
        user.DeletionScheduledFor.Should().BeNull();
    }

    // ── The check every token, refresh and sign-in makes ────────────────────────────────────

    [Fact]
    public void A_locked_account_is_refused_as_locked_before_its_deletion_is_mentioned()
    {
        // Sign-in cancels a deletion only when nothing else stands in the way; a locked account must
        // be refused for the lock, not reopened by the password.
        var user = IdentityTestData.VerifiedUser();
        user.ScheduleDeletion(Now, Wait);
        user.Lock("Suspicious sign-ins.", Now);

        user.EnsureCanAuthenticate().Error.Should().Be(UserErrors.AccountLocked);
    }

    [Fact]
    public void A_closed_account_is_refused_as_closed_before_its_deletion_is_mentioned()
    {
        var user = IdentityTestData.VerifiedUser();
        user.ScheduleDeletion(Now, Wait);
        user.Disable("Closed by staff.", Now);

        user.EnsureCanAuthenticate().Error.Should().Be(UserErrors.AccountDisabled);
    }

    [Fact]
    public void A_suspended_member_waiting_to_be_deleted_is_refused_for_the_deletion()
    {
        // Suspended members may sign in, to the appeal screen; the deletion is what is left in the way.
        var user = IdentityTestData.VerifiedUser();
        user.Suspend("Spam.", Now.AddDays(3), Now);
        user.ScheduleDeletion(Now, Wait);

        user.EnsureCanAuthenticate().Error.Should().Be(UserErrors.AccountDeletionScheduled);
    }

    // ── An erased account ────────────────────────────────────────────────────────────────────

    [Fact]
    public void Erasure_clears_the_date()
    {
        var user = IdentityTestData.VerifiedUser();
        user.ScheduleDeletion(Now, Wait);

        user.Anonymize(PhoneNumber.Create("+99900000000001"), FullName.Create("Deleted member"), Now.AddDays(30));

        user.DeletionScheduledFor.Should().BeNull();
        user.IsAnonymized.Should().BeTrue();
    }

    [Fact]
    public void An_erased_account_cannot_be_scheduled_cancelled_or_postponed()
    {
        var user = IdentityTestData.VerifiedUser();
        user.Anonymize(PhoneNumber.Create("+99900000000002"), FullName.Create("Deleted member"), Now);

        user.ScheduleDeletion(Now, Wait).Error.Should().Be(UserErrors.AccountDisabled);
        user.CancelDeletion().Error.Should().Be(UserErrors.AccountDisabled);
        user.PostponeDeletion(Now.AddDays(7)).IsFailure.Should().BeTrue();
        user.DeletionScheduledFor.Should().BeNull();
    }

    [Fact]
    public void A_closure_by_staff_is_still_announced_as_one()
    {
        // Only the erasure's own closing move carries the erasure reason; a staff closure must still
        // reach the member with the appeal it offers.
        var user = IdentityTestData.VerifiedUser();

        user.Disable("Closed by staff.", Now);

        user.DomainEvents.OfType<UserAccessStateChangedDomainEvent>().Should().ContainSingle()
            .Which.Reason.Should().Be(AccessStateChangeReason.AccountDisabled);
    }
}
