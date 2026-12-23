using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Events;
using Diaspora.Domain.Identity.Trust;
using Diaspora.Domain.Identity.Users;
using Diaspora.SharedKernel.Primitives;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Xunit;
using static Diaspora.Domain.Identity.Trust.TrustDecisionOutcome;

namespace Diaspora.UnitTests.Identity.Domain;

/// <summary>
/// What each of Trust's decisions does to an account: every outcome, on every rung of the ladder, with the
/// account open, suspended, locked and closed.
/// <para>
/// One table answers for an account that is open and for one that is suspended or locked. A restriction changes
/// where the answer is kept, never what it is.
/// </para>
/// </summary>
public sealed class TrustDecisionTests
{
    private const string StaffNote = "Asked three buyers to pay outside the platform.";

    private static readonly DateTimeOffset Now = IdentityTestData.Now;

    /// <summary>Where each decision leaves a member. A pair that is not here is refused.</summary>
    private static readonly Dictionary<(AccessState Rung, TrustDecisionOutcome Outcome), AccessState> LeavesAt = new()
    {
        [(AccessState.LimitedAccess, Submitted)] = AccessState.VerificationPending,
        [(AccessState.LimitedAccess, Granted)] = AccessState.Verified,
        [(AccessState.LimitedAccess, Unchanged)] = AccessState.LimitedAccess,

        [(AccessState.VerificationPending, UnderReview)] = AccessState.VerificationUnderReview,
        [(AccessState.VerificationPending, Granted)] = AccessState.Verified,
        [(AccessState.VerificationPending, Rejected)] = AccessState.LimitedAccess,
        [(AccessState.VerificationPending, Revoked)] = AccessState.LimitedAccess,
        [(AccessState.VerificationPending, Unchanged)] = AccessState.LimitedAccess,

        [(AccessState.VerificationUnderReview, Granted)] = AccessState.Verified,
        [(AccessState.VerificationUnderReview, Rejected)] = AccessState.LimitedAccess,
        [(AccessState.VerificationUnderReview, Revoked)] = AccessState.LimitedAccess,
        [(AccessState.VerificationUnderReview, Unchanged)] = AccessState.LimitedAccess,

        [(AccessState.Verified, Granted)] = AccessState.Verified,
        [(AccessState.Verified, Rejected)] = AccessState.LimitedAccess,
        [(AccessState.Verified, Revoked)] = AccessState.LimitedAccess,
        [(AccessState.Verified, Unchanged)] = AccessState.Verified
    };

    /// <summary>Every rung a member can stand on, with every decision Trust can send about them.</summary>
    public static TheoryData<string, TrustDecisionOutcome> OnEveryRung
    {
        get
        {
            var data = new TheoryData<string, TrustDecisionOutcome>();

            foreach (var rung in AccessState.All.Where(state => !state.IsRestricted))
            {
                foreach (var outcome in Enum.GetValues<TrustDecisionOutcome>())
                {
                    data.Add(rung.Name, outcome);
                }
            }

            return data;
        }
    }

    /// <summary>The same, under each restriction that can be placed there and lifted again.</summary>
    public static TheoryData<string, string, TrustDecisionOutcome> UnderEveryRestriction
    {
        get
        {
            var data = new TheoryData<string, string, TrustDecisionOutcome>();

            foreach (var restriction in new[] { AccessState.Suspended, AccessState.Locked })
            {
                foreach (var rung in AccessState.All.Where(state => !state.IsRestricted && state.CanTransitionTo(restriction)))
                {
                    foreach (var outcome in Enum.GetValues<TrustDecisionOutcome>())
                    {
                        data.Add(restriction.Name, rung.Name, outcome);
                    }
                }
            }

            return data;
        }
    }

    // ── An open account ───────────────────────────────────

    [Theory]
    [MemberData(nameof(OnEveryRung))]
    public void An_open_account_moves_to_where_the_decision_leaves_it(string rungName, TrustDecisionOutcome outcome)
    {
        var rung = Enumeration.FromName<AccessState>(rungName);
        var user = MemberAt(rung);

        var result = Decide(user, outcome);

        var expected = LeavesAt.GetValueOrDefault((rung, outcome));

        result.IsSuccess.Should().Be(expected is not null);
        user.AccessState.Should().Be(expected ?? rung);
        Announced(user).Should().Equal(
            expected is null || expected == rung ? [] : [(rung.Name, expected.Name)],
            "the member hears once, about where they started and where they ended up, and only if they moved");
    }

    // ── A restricted one ───────────────────────────────────

    [Theory]
    [MemberData(nameof(UnderEveryRestriction))]
    public void A_restriction_stays_and_the_decision_waits_for_its_end(
        string restrictionName, string rungName, TrustDecisionOutcome outcome)
    {
        var restriction = Enumeration.FromName<AccessState>(restrictionName);
        var rung = Enumeration.FromName<AccessState>(rungName);
        var user = MemberAt(rung);
        var until = Restrict(user, restriction);
        user.ClearDomainEvents();

        var result = Decide(user, outcome);

        var expected = LeavesAt.GetValueOrDefault((rung, outcome));

        result.IsSuccess.Should().Be(expected is not null);
        user.AccessState.Should().Be(restriction);
        user.StatusReason.Should().Be(StaffNote, "the member still reads why staff stopped them");
        user.SuspendedUntil.Should().Be(until);
        user.DomainEvents.Should().BeEmpty("nothing has changed yet that anybody could be told about");

        user.Reinstate(Now, AccessStateChangeReason.ModerationReinstatement).IsSuccess.Should().BeTrue();

        user.AccessState.Should().Be(expected ?? rung, "they stand where their checks have brought them");
        Announced(user).Should().Equal((restriction.Name, (expected ?? rung).Name));
    }

    [Fact]
    public void A_suspension_keeps_the_reason_code_staff_gave_it()
    {
        var user = MemberAt(AccessState.LimitedAccess);
        user.Suspend(StaffNote, null, Now, "FraudOrScam");

        Decide(user, Granted);

        user.StatusReasonCode.Should().Be("FraudOrScam");
    }

    // ── A closed one ───────────────────────────────────

    [Theory]
    [MemberData(nameof(OnEveryRung))]
    public void A_closed_account_takes_no_decision(string rungName, TrustDecisionOutcome outcome)
    {
        var user = MemberAt(Enumeration.FromName<AccessState>(rungName));
        user.Disable(StaffNote, Now).IsSuccess.Should().BeTrue();
        user.ClearDomainEvents();

        var result = Decide(user, outcome);

        result.Error.Should().Be(UserErrors.AccountDisabled);
        user.AccessState.Should().Be(AccessState.Disabled);
        user.StatusReason.Should().Be(StaffNote);
        user.DomainEvents.Should().BeEmpty();

        user.Reactivate(Now).IsSuccess.Should().BeTrue();

        user.AccessState.Should().Be(AccessState.LimitedAccess, "trust is earned again after a closure");
    }

    // ── Members and decisions ───────────────────────────────────

    /// <summary>A member on the given rung, brought there the way members are.</summary>
    private static User MemberAt(AccessState rung)
    {
        (AccessState Rung, Func<User, Result> Climb)[] ladder =
        [
            (AccessState.PhoneVerificationPending, user => user.BeginPhoneVerification(Now)),
            (AccessState.LimitedAccess, user => user.ConfirmPhoneVerified(Now)),
            (AccessState.VerificationPending, user => user.RequestVerification(Now)),
            (AccessState.VerificationUnderReview, user => Decide(user, UnderReview)),
            (AccessState.Verified, user => Decide(user, Granted))
        ];

        var member = IdentityTestData.RegisterUser();

        foreach (var (_, climb) in ladder.TakeWhile(step => step.Rung.Id <= rung.Id))
        {
            climb(member).IsSuccess.Should().BeTrue();
        }

        member.AccessState.Should().Be(rung, "the starting point");
        member.ClearDomainEvents();

        return member;
    }

    /// <summary>Suspends or locks the member, and says when the restriction ends, if it does by itself.</summary>
    private static DateTimeOffset? Restrict(User user, AccessState restriction)
    {
        DateTimeOffset? until = restriction == AccessState.Suspended ? Now.AddDays(7) : null;

        var placed = until is null ? user.Lock(StaffNote, Now) : user.Suspend(StaffNote, until, Now);
        placed.IsSuccess.Should().BeTrue();

        return until;
    }

    private static Result Decide(User user, TrustDecisionOutcome outcome) =>
        user.ApplyTrustDecision(TrustDecision.Create(outcome, Now, "The reviewer's words."), Now);

    private static IEnumerable<(string From, string To)> Announced(User user) =>
        user.DomainEvents.OfType<UserAccessStateChangedDomainEvent>().Select(change => (change.FromState, change.ToState));
}
