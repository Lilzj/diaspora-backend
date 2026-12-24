using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Errors;
using Diaspora.Modules.Guides.Domain.Events;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Guides;

/// <summary>
/// The guide's trust mark, which is a projection of Trust's decision and never a decision of
/// its own.
/// <para>
/// Nothing on the aggregate can grant a badge. Submission records that a claim went out;
/// every other transition arrives from a handler for a Trust integration event. That delivery
/// is <b>at-least-once and unordered</b>, which is the whole reason the guard exists: a
/// redelivery of last month's approval, arriving after this month's revocation, would
/// otherwise silently re-verify a guide Trust has already taken the badge from — and a
/// verified badge on wrong advice is exactly the failure the badge is supposed to prevent.
/// </para>
/// <para>
/// A guide can be checked more than once (24 Dec 2026). It keeps its badge while one approved check stands, and the mark
/// names that one.
/// </para>
/// </summary>
public class GuideTrustMarkTests
{
    private static readonly DateTimeOffset Submitted = GuideLifecycleTests.Now;
    private static readonly DateTimeOffset Approved = Submitted.AddDays(1);
    private static readonly DateTimeOffset Revoked = Submitted.AddDays(30);

    private static readonly Guid CaseId = Guid.Parse("00000000-0000-0000-0000-0000000000c1");

    // ── Submission ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_new_guide_carries_no_claim_at_all()
    {
        var guide = GuideLifecycleTests.Draft();

        guide.TrustMark.Should().Be(GuideTrustMark.None);
        guide.TrustMark.State.Should().Be(GuideVerificationState.None);
        guide.TrustMark.ChangedAt.Should().BeNull();
    }

    [Fact]
    public void Only_a_published_guide_may_be_submitted_for_verification()
    {
        var guide = GuideLifecycleTests.Drafted();

        var submitted = guide.SubmitForVerification(Submitted, GuideLifecycleTests.Author);

        submitted.IsFailure.Should().BeTrue();
        submitted.Error.Should().Be(GuideErrors.NotPublished,
            "verifying a draft would badge content nobody has seen");
    }

    [Fact]
    public void Submitting_stamps_the_case_identifier_so_that_the_guide_hears_the_outcome()
    {
        var guide = GuideLifecycleTests.Published();
        guide.ClearDomainEvents();

        var submitted = guide.SubmitForVerification(Submitted, GuideLifecycleTests.Author, CaseId);

        submitted.IsSuccess.Should().BeTrue();
        guide.TrustMark.State.Should().Be(GuideVerificationState.Pending);
        guide.TrustMark.VerificationId.Should().Be(CaseId, "a guide that names no case has not asked for a check");
        guide.TrustMark.ChangedAt.Should().Be(Submitted);

        var requested = guide.DomainEvents.OfType<GuideVerificationRequestedDomainEvent>().Single();
        requested.RequestedBy.Should().Be(GuideLifecycleTests.Author);
        requested.RequestedAt.Should().Be(Submitted);
    }

    [Fact]
    public void A_second_submission_while_one_is_under_review_is_refused()
    {
        var guide = GuideLifecycleTests.Published();

        guide.SubmitForVerification(Submitted, GuideLifecycleTests.Author, CaseId)
            .IsSuccess.Should().BeTrue();

        var again = guide.SubmitForVerification(
            Submitted.AddHours(1), GuideLifecycleTests.Author, CaseId, isDuplicate: true);

        again.IsFailure.Should().BeTrue("Trust answers with the case that is open");
        again.Error.Should().Be(GuideErrors.VerificationAlreadyPending);
        guide.SubmitForVerification(Submitted.AddHours(1), GuideLifecycleTests.Author)
            .Error.Should().Be(GuideErrors.VerificationAlreadyPending, "whoever decides it may name no case");

        guide.TrustMark.ChangedAt.Should().Be(Submitted);
    }

    /// <summary>Trust opens another only when the last one has its answer, so the guide has missed that answer.</summary>
    [Fact]
    public void A_different_case_replaces_the_one_being_waited_for()
    {
        var guide = PendingReview();
        var another = Guid.NewGuid();

        guide.SubmitForVerification(Submitted.AddDays(1), GuideLifecycleTests.Author, another)
            .IsSuccess.Should().BeTrue();

        guide.TrustMark.Should().Be(GuideTrustMark.Pending(Submitted.AddDays(1), another));
    }

    /// <summary>
    /// The owner decided so on 24 Dec 2026: the check that gave the badge still stands. Nothing is written, because the
    /// author may be editing the guide.
    /// </summary>
    [Fact]
    public void A_guide_keeps_its_badge_while_another_check_is_open()
    {
        var guide = VerifiedGuide();
        var (mark, revision) = (guide.TrustMark, guide.Revision);
        var second = Guid.NewGuid();
        guide.ClearDomainEvents();

        guide.SubmitForVerification(Revoked, GuideLifecycleTests.Author, second).IsSuccess.Should().BeTrue();

        guide.TrustMark.Should().Be(mark);
        guide.Revision.Should().Be(revision);
        guide.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<GuideVerificationRequestedDomainEvent>();

        guide.SubmitForVerification(Revoked, GuideLifecycleTests.Author, second, isDuplicate: true)
            .Error.Should().Be(GuideErrors.VerificationAlreadyPending);
    }

    [Fact]
    public void A_guide_whose_claim_was_refused_may_be_submitted_again()
    {
        var guide = GuideLifecycleTests.Published();

        guide.SubmitForVerification(Submitted, GuideLifecycleTests.Author, CaseId)
            .IsSuccess.Should().BeTrue();

        guide.ApplyVerificationDecision(
            GuideVerificationState.None, CaseId, badge: null, "Sources not checkable.", Approved)
            .IsSuccess.Should().BeTrue();

        var resubmitted = guide.SubmitForVerification(
            Approved.AddDays(1), GuideLifecycleTests.Author, Guid.NewGuid());

        resubmitted.IsSuccess.Should().BeTrue(
            "an author who fixed the sources must have a way back");
    }

    // ── Applying an outcome ─────────────────────────────────────────────────────────────────

    [Fact]
    public void An_approval_grants_the_badge_and_announces_the_change()
    {
        var guide = PendingReview();
        guide.ClearDomainEvents();

        guide.ApplyVerificationDecision(
            GuideVerificationState.Verified, CaseId, "expert-reviewed", reason: null, Approved)
            .IsSuccess.Should().BeTrue();

        guide.TrustMark.State.Should().Be(GuideVerificationState.Verified);
        guide.TrustMark.Badge.Should().Be("expert-reviewed");
        guide.TrustMark.VerifiedAt.Should().Be(Approved);
        guide.TrustMark.ChangedAt.Should().Be(Approved);

        var changed = guide.DomainEvents.OfType<GuideVerificationChangedDomainEvent>().Single();
        changed.PreviousState.Should().Be(GuideVerificationState.Pending);
        changed.CurrentState.Should().Be(GuideVerificationState.Verified);
        changed.ChangedAt.Should().Be(Approved);
    }

    [Fact]
    public void A_revocation_takes_the_badge_back_and_keeps_the_reason_for_the_author()
    {
        var guide = VerifiedGuide();
        guide.ClearDomainEvents();

        guide.ApplyVerificationDecision(
            GuideVerificationState.Revoked, CaseId, badge: null, "The visa rule changed.", Revoked)
            .IsSuccess.Should().BeTrue();

        guide.TrustMark.State.Should().Be(GuideVerificationState.Revoked);
        guide.TrustMark.Badge.Should().BeNull();
        guide.TrustMark.VerifiedAt.Should().BeNull();
        guide.TrustMark.Reason.Should().Be("The visa rule changed.");

        guide.DomainEvents.OfType<GuideVerificationChangedDomainEvent>().Single()
            .PreviousState.Should().Be(GuideVerificationState.Verified);
    }

    [Fact]
    public void A_redelivered_decision_that_changes_nothing_announces_nothing()
    {
        var guide = VerifiedGuide();
        guide.ClearDomainEvents();

        // The same approval, delivered a second time a moment later. At-least-once delivery
        // makes this the ordinary case, not the exotic one.
        guide.ApplyVerificationDecision(
            GuideVerificationState.Verified, CaseId, "expert-reviewed", reason: null,
            Approved.AddTicks(1)).IsSuccess.Should().BeTrue();

        guide.TrustMark.State.Should().Be(GuideVerificationState.Verified);

        guide.DomainEvents.OfType<GuideVerificationChangedDomainEvent>().Should().BeEmpty(
            "a duplicate delivery must not notify the author twice that they were verified");
    }

    // ── The check that stands (24 Dec 2026) ─────────────────────────────────────────────────

    /// <summary>
    /// The mark keeps the date Trust gave the check, so that its withdrawal is never taken for an older decision. The
    /// change is announced as of when the guide changed.
    /// </summary>
    [Fact]
    public void The_check_that_stands_is_dated_by_trust_and_announced_as_of_now()
    {
        var guide = PendingReview();
        guide.ClearDomainEvents();

        guide.ApplyStandingVerification(CaseId, Approved, Revoked);

        guide.TrustMark.Should().Be(GuideTrustMark.Verified(CaseId, badge: null, Approved));
        guide.DomainEvents.OfType<GuideVerificationChangedDomainEvent>().Should().ContainSingle()
            .Which.ChangedAt.Should().Be(Revoked);
    }

    [Fact]
    public void The_badge_moves_to_the_check_that_is_left_without_a_word()
    {
        var guide = VerifiedGuide();
        var left = Guid.NewGuid();
        guide.ClearDomainEvents();

        guide.ApplyStandingVerification(left, Approved.AddDays(1), Revoked);
        var revision = guide.Revision;
        guide.ApplyStandingVerification(left, Approved.AddDays(1), Revoked.AddDays(1));

        guide.TrustMark.Should().Be(GuideTrustMark.Verified(left, badge: null, Approved.AddDays(1)));
        guide.DomainEvents.Should().BeEmpty("a reader sees the same badge");
        guide.Revision.Should().Be(revision, "the author may be editing it, and this is no reason to refuse their save");
    }

    // ── The staleness guard, which is the point of this suite ───────────────────────────────

    [Fact]
    public void A_stale_approval_arriving_after_a_revocation_cannot_re_verify_the_guide()
    {
        var guide = VerifiedGuide();

        guide.ApplyVerificationDecision(
            GuideVerificationState.Revoked, CaseId, badge: null, "The advice is out of date.",
            Revoked).IsSuccess.Should().BeTrue();

        guide.ClearDomainEvents();

        // The broker redelivers the original approval, weeks late and out of order.
        var replayed = guide.ApplyVerificationDecision(
            GuideVerificationState.Verified, CaseId, "expert-reviewed", reason: null, Approved);

        replayed.IsSuccess.Should().BeTrue(
            "from the handler's point of view the event was processed correctly, so it must not " +
            "be retried forever");

        guide.TrustMark.State.Should().Be(GuideVerificationState.Revoked,
            "a verified badge on advice Trust has withdrawn is the exact failure the badge exists " +
            "to prevent");

        guide.TrustMark.Reason.Should().Be("The advice is out of date.");
        guide.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_decision_bearing_the_same_instant_as_the_current_mark_is_dropped()
    {
        var guide = VerifiedGuide();
        guide.ClearDomainEvents();

        guide.ApplyVerificationDecision(
            GuideVerificationState.Revoked, CaseId, badge: null, "Duplicate.", Approved)
            .IsSuccess.Should().BeTrue();

        guide.TrustMark.State.Should().Be(GuideVerificationState.Verified,
            "equal timestamps cannot be ordered, so the stored decision wins and the redelivery loses");

        guide.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_newer_decision_always_wins_however_many_stale_ones_arrive_first()
    {
        var guide = VerifiedGuide();

        // A burst of redeliveries in every wrong order, then the real one.
        guide.ApplyVerificationDecision(
            GuideVerificationState.None, CaseId, null, "stale clear", Submitted);

        guide.ApplyVerificationDecision(
            GuideVerificationState.Pending, CaseId, null, null, Submitted.AddHours(1));

        guide.TrustMark.State.Should().Be(GuideVerificationState.Verified);

        guide.ApplyVerificationDecision(
            GuideVerificationState.Revoked, CaseId, null, "Genuinely revoked.", Revoked)
            .IsSuccess.Should().BeTrue();

        guide.TrustMark.State.Should().Be(GuideVerificationState.Revoked);
        guide.TrustMark.ChangedAt.Should().Be(Revoked);
    }

    [Fact]
    public void An_unclaimed_guide_accepts_any_decision_because_it_has_nothing_to_compare_against()
    {
        // A decision that arrives across a deployment gap, for a claim this instance never saw
        // submitted, still has to land.
        var guide = GuideLifecycleTests.Published();

        guide.TrustMark.ChangedAt.Should().BeNull();

        guide.ApplyVerificationDecision(
            GuideVerificationState.Verified, CaseId, "expert-reviewed", null, Approved)
            .IsSuccess.Should().BeTrue();

        guide.TrustMark.State.Should().Be(GuideVerificationState.Verified);
    }

    [Fact]
    public void Clearing_a_mark_keeps_the_reason_and_the_case()
    {
        var guide = VerifiedGuide();

        guide.ApplyVerificationDecision(
            GuideVerificationState.None, CaseId, badge: null, "The reviewer declined.",
            Approved.AddDays(1)).IsSuccess.Should().BeTrue();

        guide.TrustMark.State.Should().Be(GuideVerificationState.None);
        guide.TrustMark.VerificationId.Should().Be(CaseId,
            "Trust may still approve it, the rest of it or all of it on appeal, and a guide that names no case " +
            "hears nothing");
        guide.TrustMark.Reason.Should().Be("The reviewer declined.");
        guide.TrustMark.Badge.Should().BeNull();
    }

    /// <summary>A reviewer may write twice as much as the page keeps, and the answer still has to land.</summary>
    [Fact]
    public void A_reason_longer_than_the_mark_keeps_is_cut()
    {
        var written = new string('x', GuideTrustMark.MaxReasonLength * 2);

        GuideTrustMark.Cleared(CaseId, written, Approved).Reason.Should().HaveLength(GuideTrustMark.MaxReasonLength);
        GuideTrustMark.Revoked(CaseId, written, Approved).Reason.Should().HaveLength(GuideTrustMark.MaxReasonLength);
    }

    [Fact]
    public void The_mark_reports_whether_a_decision_is_older_than_itself()
    {
        var mark = GuideTrustMark.Verified(CaseId, "expert-reviewed", Approved);

        mark.IsNewerThan(CaseId, Approved.AddSeconds(-1)).Should().BeTrue();
        mark.IsNewerThan(CaseId, Approved).Should().BeTrue("equal is not newer, so the redelivery loses");
        mark.IsNewerThan(CaseId, Approved.AddSeconds(1)).Should().BeFalse();
        mark.IsNewerThan(Guid.NewGuid(), Approved.AddSeconds(1)).Should().BeFalse("the later decision counts, on any case");

        GuideTrustMark.None.IsNewerThan(CaseId, Approved).Should().BeFalse(
            "an unclaimed mark has no decision to be newer than");
    }

    /// <summary>It holds the moment of asking, by a clock that need not agree with Trust's (24 Dec 2026).</summary>
    [Fact]
    public void A_pending_mark_waits_for_its_own_case_whatever_the_date()
    {
        var mark = GuideTrustMark.Pending(Submitted, CaseId);

        mark.IsNewerThan(CaseId, Submitted.AddSeconds(-1)).Should().BeFalse();
        mark.IsNewerThan(Guid.NewGuid(), Revoked).Should().BeTrue(
            "Trust opens a case only when the last one has its answer, so news of any other is older");
    }

    // ── When the author is erased and the guide stays (23 Dec 2026) ──────────────────────────

    /// <summary>What a reviewer wrote was for the author, and no reader ever saw it.</summary>
    [Theory]
    [InlineData(GuideVerificationState.Pending)]
    [InlineData(GuideVerificationState.None)]
    [InlineData(GuideVerificationState.Revoked)]
    public void A_check_that_gave_no_badge_goes_without_a_word(GuideVerificationState outcome)
    {
        var guide = PendingReview();

        if (outcome != GuideVerificationState.Pending)
        {
            guide.ApplyVerificationDecision(outcome, CaseId, badge: null, "The author copied it.", Approved)
                .IsSuccess.Should().BeTrue();
        }

        guide.ClearDomainEvents();
        var revision = guide.Revision;
        guide.HoldsAnUngrantedCheck.Should().BeTrue();

        guide.ForgetUngrantedCheck();

        guide.TrustMark.Should().Be(GuideTrustMark.None);
        guide.HoldsAnUngrantedCheck.Should().BeFalse();
        guide.DomainEvents.Should().BeEmpty();
        guide.Revision.Should().Be(revision + 1,
            "an answer read before this and saved after it would put the sentence back");
    }

    [Fact]
    public void A_badge_stays_and_trust_can_still_take_it_back()
    {
        var guide = VerifiedGuide();
        var (mark, revision) = (guide.TrustMark, guide.Revision);
        guide.HoldsAnUngrantedCheck.Should().BeFalse();

        guide.ForgetUngrantedCheck();

        guide.TrustMark.Should().Be(mark, "a guide that names no case hears nothing from Trust");
        guide.Revision.Should().Be(revision);
    }

    [Fact]
    public void A_guide_that_was_never_checked_is_not_touched()
    {
        var guide = GuideLifecycleTests.Published();
        var revision = guide.Revision;
        guide.HoldsAnUngrantedCheck.Should().BeFalse();

        guide.ForgetUngrantedCheck();

        guide.Revision.Should().Be(revision);
    }

    // ── Builders ────────────────────────────────────────────────────────────────────────────

    private static Guide PendingReview()
    {
        var guide = GuideLifecycleTests.Published();

        guide.SubmitForVerification(Submitted, GuideLifecycleTests.Author, CaseId)
            .IsSuccess.Should().BeTrue();

        return guide;
    }

    private static Guide VerifiedGuide()
    {
        var guide = PendingReview();

        guide.ApplyVerificationDecision(
            GuideVerificationState.Verified, CaseId, "expert-reviewed", reason: null, Approved)
            .IsSuccess.Should().BeTrue();

        return guide;
    }
}
