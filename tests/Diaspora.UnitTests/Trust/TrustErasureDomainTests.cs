using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Domain.Events;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// What each of Trust's aggregates lets go of when a member deletes their account, and what it keeps — 23 Dec 2026,
/// PR 6.
/// <para>
/// Two things are the same for all of them. Nothing here raises an event: seven modules act when a check is
/// withdrawn or lapses, and nobody decided anything. And what stays can still be acted on afterwards, which is why
/// it stays.
/// </para>
/// </summary>
public sealed class TrustErasureDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly UserId Member = UserId.From(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly UserId Reviewer = UserId.From(Guid.Parse("22222222-2222-2222-2222-222222222222"));
    private static readonly UserId SecondReviewer = UserId.From(Guid.Parse("33333333-3333-3333-3333-333333333333"));

    private const string Forgotten = "Deleted member";

    // ── A check about something else ─────────────────────────────────────────────────────────

    /// <summary>
    /// Asked of the decisions and not only of the status. A check that lapsed, was withdrawn or is under appeal is
    /// still the record of a badge that somebody's page carried. One approved only in part never gave a badge.
    /// </summary>
    [Theory]
    [InlineData("waiting", false)]
    [InlineData("refused", false)]
    [InlineData("refused and appealed", false)]
    [InlineData("granted", true)]
    [InlineData("granted in part", false)]
    [InlineData("granted in part and withdrawn", false)]
    [InlineData("granted in part and appealed", false)]
    [InlineData("granted in part, then the rest", true)]
    [InlineData("granted by a rule", true)]
    [InlineData("lapsed", true)]
    [InlineData("withdrawn", true)]
    [InlineData("withdrawn and appealed", true)]
    [InlineData("granted and to be checked again", true)]
    public void A_check_knows_whether_it_was_ever_granted(string history, bool granted) =>
        CheckThatWas(history).WasEverGranted.Should().Be(granted);

    [Fact]
    public void A_check_that_stays_loses_everything_that_was_sent_with_it()
    {
        var check = CheckThatWas("withdrawn");
        check.HoldsWhatWasSent.Should().BeTrue();
        check.ClearDomainEvents();

        check.ForgetWhatWasSent();

        check.HoldsWhatWasSent.Should().BeFalse("a second run would find nothing to clear");
        check.Documents.Should().BeEmpty();
        check.ExpertiseAreas.Should().BeEmpty();
        check.SelfieStorageKey.Should().BeNull();
        check.SupportingNotes.Should().BeNull();
        check.SubmissionMetadata.Should().BeNull();
        check.SubjectName.Should().BeNull();
        check.Nationality.Should().BeNull();
        check.ResidenceCountry.Should().BeNull();
        check.TargetCountry.Should().BeNull();
        check.ArrivalDate.Should().BeNull();
        check.RejectionDetails.Should().BeNull();
        check.Reviews.Should().OnlyContain(review => review.Notes == null);

        check.DomainEvents.Should().BeEmpty("nobody decided anything");
    }

    [Fact]
    public void What_a_check_that_stays_is_about_and_what_was_decided_stay_with_it()
    {
        var check = CheckThatWas("granted");
        var (subject, granted, expires) = (check.SubjectId, check.ReviewedAt, check.ExpiresAt);

        check.ForgetWhatWasSent();

        check.UserId.Should().Be(Member, "it points at an account that no longer names anybody");
        check.SubjectType.Should().Be("Organization");
        check.SubjectId.Should().Be(subject);
        check.RequestedBy.Should().Be("CommunityLife");
        check.Status.Should().Be(VerificationStatus.Approved);
        check.SubmittedAt.Should().Be(Now.AddDays(-20));
        check.ReviewedAt.Should().Be(granted);
        check.ExpiresAt.Should().Be(expires);
        check.IsGranted(Now).Should().BeTrue("the organisation is still verified");

        var decision = check.Reviews.Should().ContainSingle().Subject;
        decision.ReviewerId.Should().Be(Reviewer);
        decision.DecidedByName.Should().Be("Nadia Karim", "the reviewer has not left");
        decision.ToStatus.Should().Be(VerificationStatus.Approved);
    }

    /// <summary>The reason it is kept at all.</summary>
    [Fact]
    public void A_check_that_stays_can_still_lapse_and_still_be_withdrawn()
    {
        var lapsing = CheckThatWas("granted");
        lapsing.ForgetWhatWasSent();
        lapsing.ClearDomainEvents();

        lapsing.IsGranted(lapsing.ExpiresAt!.Value).Should().BeFalse("it lapses on its day");
        lapsing.Expire(lapsing.ExpiresAt.Value);

        lapsing.Status.Should().Be(VerificationStatus.Expired);
        lapsing.DomainEvents.OfType<VerificationExpiredDomainEvent>().Should().ContainSingle(
            "the module that shows the badge has to hear of it");

        var withdrawn = CheckThatWas("granted");
        withdrawn.ForgetWhatWasSent();
        withdrawn.ClearDomainEvents();

        withdrawn.Revoke(SecondReviewer, "Tomasz Lewandowski", "The register has struck it off.", Now);

        withdrawn.Status.Should().Be(VerificationStatus.Revoked);
        withdrawn.DomainEvents.OfType<VerificationRevokedDomainEvent>().Should().ContainSingle();
    }

    [Theory]
    [InlineData("withdrawn and appealed", VerificationStatus.Revoked)]
    [InlineData("refused and appealed", VerificationStatus.Rejected)]
    [InlineData("granted in part and appealed", VerificationStatus.PartiallyApproved)]
    [InlineData("granted", VerificationStatus.Approved)]
    public void An_appeal_that_is_dropped_leaves_the_decision_it_was_made_against(
        string history, VerificationStatus after)
    {
        var check = CheckThatWas(history);
        var decisions = check.Reviews.Count;
        check.ClearDomainEvents();

        check.DropAppeal();

        check.Status.Should().Be(after);
        check.Reviews.Should().HaveCount(decisions, "nobody decided anything");
        check.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_member_of_staff_who_leaves_takes_their_name_off_their_own_decisions_and_nobody_elses()
    {
        var check = CheckThatWas("withdrawn");
        check.Reviews.Select(review => review.DecidedByName).Should().Equal("Nadia Karim", "Tomasz Lewandowski");

        check.ForgetReviewer(Reviewer, Forgotten);

        check.Reviews.Select(review => review.DecidedByName).Should().Equal(Forgotten, "Tomasz Lewandowski");
        check.Reviews.Select(review => review.ReviewerId).Should().Equal(
            [Reviewer, SecondReviewer], "it is still known to be two people and not one");
        check.Reviews.Select(review => review.Notes).Should().NotContainNulls("the check is somebody else's");
    }

    // ── An appeal, a confirmation ────────────────────────────────────────────────────────────

    [Fact]
    public void An_appeal_loses_its_files_and_keeps_what_was_argued()
    {
        var appeal = Appeal.File(Member, AppealType.Content, Guid.NewGuid().ToString(), "The advert is genuine.", Now);
        appeal.AttachEvidence("media:5a1f0c9e-0000-4000-8000-000000000001");

        appeal.Withdraw(Now);
        appeal.ForgetEvidence();

        appeal.EvidenceKeys.Should().BeEmpty();
        appeal.IsOpen.Should().BeFalse("it leaves the staff queue");
        appeal.Reason.Should().Be("The advert is genuine.");
    }

    [Fact]
    public void A_confirmation_loses_its_note_and_still_counts()
    {
        var author = UserId.New();
        var confirmation = CommunityContribution.Record(
            Member, author, "community-update", "u-1", Now, "GB", "I queued there this morning.");

        confirmation.ForgetNote();

        confirmation.Note.Should().BeNull();
        confirmation.AuthorUserId.Should().Be(author);
        confirmation.TargetId.Should().Be("u-1");
        confirmation.CountryCode.Should().Be("GB");
    }

    // ── The profile ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A profile outlives its member only when it says something against them. An open appeal also reads "under
    /// review", and that is the member asking a question.
    /// </summary>
    [Theory]
    [InlineData("nothing", false)]
    [InlineData("a violation", false)]
    [InlineData("an open appeal", false)]
    [InlineData("two warnings", true)]
    [InlineData("two warnings and an open appeal", true)]
    [InlineData("three upheld spam reports", true)]
    [InlineData("a suspension", true)]
    public void A_profile_knows_whether_it_records_a_finding(string about, bool finding) =>
        ProfileWith(about).RecordsAFinding.Should().Be(finding);

    [Fact]
    public void A_profile_that_stays_says_what_was_found_and_nothing_that_spoke_for_the_member()
    {
        var profile = ProfileWith("two warnings and an open appeal");
        profile.Badges.Should().NotBeEmpty();
        profile.Countries.Should().NotBeEmpty();
        profile.Tier.Should().Be(TrustTier.Verified);
        profile.ClearDomainEvents();

        profile.KeepOnlyTheFinding();

        profile.Badges.Should().BeEmpty();
        profile.Countries.Should().BeEmpty();
        profile.Grants.Should().BeEmpty();
        profile.Tier.Should().Be(TrustTier.Untrusted);
        profile.TierChangedAt.Should().BeNull();
        profile.ActiveAppealCount.Should().Be(0, "the appeal is withdrawn");

        profile.Health.Should().Be(AccountHealth.UnderReview);
        profile.WarningCount.Should().Be(2);
        profile.HealthReasons.Should().NotBeNullOrWhiteSpace();
        profile.RecordsAFinding.Should().BeTrue("a second run has to keep it too");

        profile.DomainEvents.Should().BeEmpty("no badge was taken back and nobody lost a level");
    }

    // ── A case ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A case holds one report from each reporter, and the database enforces it. One empty identifier for everybody
    /// who has gone would make two of them the same reporter.
    /// </summary>
    [Fact]
    public void Two_reporters_who_have_gone_stay_two_reports_word_for_word()
    {
        var (first, second, third) = (UserId.New(), UserId.New(), UserId.New());
        var item = CaseReportedBy(first, second, third);

        item.ForgetReporter(first);
        item.ForgetReporter(second);

        item.Reports.Select(report => report.ReporterId).Should().OnlyHaveUniqueItems()
            .And.NotContain([first, second]).And.Contain(third);
        item.Reports.Select(report => report.ReporterIsForgotten).Should().Equal(true, true, false);
        item.Reports.Select(report => report.Detail).Should().Equal("Said 1.", "Said 2.", "Said 3.");
        item.ReportCount.Should().Be(3, "what they said still counts");
        item.IsListed.Should().BeTrue();
    }

    [Fact]
    public void A_decision_tells_only_the_reporters_who_are_still_there()
    {
        var (gone, here) = (UserId.New(), UserId.New());
        var item = CaseReportedBy(gone, here);
        item.ForgetReporter(gone);

        item.Assign(Reviewer, Now);
        item.Decide(
            Reviewer, ModerationOutcome.HidePendingReview, ModerationReasonCode.FraudOrScam, "Asks for money.", Now);

        var taken = item.DomainEvents.OfType<ModerationActionTakenDomainEvent>().Should().ContainSingle().Subject;
        taken.ReporterIds.Should().Equal(here.Value);
        taken.ModuleReportIds.Should().BeEquivalentTo(
            item.Reports.Select(report => report.ModuleReportId),
            "each module closes its own report, whoever filed it");
    }

    [Fact]
    public void A_report_delivered_again_after_its_reporter_has_gone_is_not_a_second_one()
    {
        var reporter = UserId.New();
        var moduleReport = Guid.NewGuid();
        var item = NewCase();
        AddReport(item, reporter, moduleReport).Should().BeTrue();
        item.ForgetReporter(reporter);

        AddReport(item, reporter, moduleReport).Should().BeFalse(
            "the row no longer names them, and it is the same row");

        item.Reports.Should().ContainSingle();
        AddReport(item, UserId.New(), Guid.NewGuid()).Should().BeTrue("somebody else's report is still taken");
    }

    [Fact]
    public void A_case_whose_appeal_is_dropped_stands_as_it_did_and_keeps_its_deadline()
    {
        var item = CaseReportedBy(UserId.New());
        item.Assign(Reviewer, Now);
        item.Decide(Reviewer, ModerationOutcome.Remove, ModerationReasonCode.FraudOrScam, "Asks for money.", Now);
        item.CompleteSecondReview(SecondReviewer, true, null, "It does ask for money.", Now);
        var deadline = item.AppealDeadline;
        item.MarkAppealed(Now);
        item.ClearDomainEvents();

        item.DropAppeal(Now.AddDays(1));

        item.Status.Should().Be(ModerationQueueStatus.Rejected);
        item.CurrentOutcome.Should().Be(ModerationOutcome.Remove);
        item.AppealDeadline.Should().Be(deadline, "nobody looked at the appeal and turned it down");
        item.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_case_nobody_appealed_is_left_as_it_is()
    {
        var item = CaseReportedBy(UserId.New());

        item.DropAppeal(Now);

        item.Status.Should().Be(ModerationQueueStatus.PendingReview);
        item.ResolvedAt.Should().BeNull();
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    /// <summary>One about an organisation, sent with everything there is to send, taken through its history.</summary>
    private static VerificationRequest CheckThatWas(string history)
    {
        var check = VerificationRequest.Open(Member, VerificationType.Organization, Now.AddDays(-20))
            .WithSubject(
                "Organization",
                Guid.NewGuid(),
                requestedBy: "CommunityLife",
                metadata: "legalName=Harbour",
                name: "Harbour House")
            .WithDiasporaClaim("GH", "GB")
            .WithNotes("I am the treasurer.")
            .WithResidencyClaim("GB", new DateOnly(2019, 3, 1), ["Housing"])
            .WithSelfie("verification/selfie.jpg");
        check.AttachDocument(VerificationDocumentType.Passport, "verification/passport.jpg", Now.AddDays(-20));
        check.Queue(Now.AddDays(-20));

        switch (history)
        {
            case "waiting":
                break;

            case "refused" or "refused and appealed":
                check.Reject(
                    Reviewer,
                    "Nadia Karim",
                    VerificationRejectionReason.INVALID_DOCUMENT,
                    "Unreadable.",
                    Now.AddDays(-9));
                break;

            case "granted by a rule":
                check.AutoApprove("known-register", "On the register.", Now.AddDays(-9), Now.AddDays(300));
                break;

            case "granted in part" or "granted in part and withdrawn" or "granted in part and appealed"
                or "granted in part, then the rest":
                check.PartiallyApprove(
                    Reviewer,
                    "Nadia Karim",
                    "The extract from the register is still missing.",
                    notes: null,
                    Now.AddDays(-9));
                break;

            default:
                check.Approve(
                    Reviewer,
                    "Nadia Karim",
                    "The documents check out.",
                    Now.AddDays(-9),
                    Now.AddDays(300));
                break;
        }

        switch (history)
        {
            case "lapsed":
                check.Expire(Now.AddDays(-1));
                break;

            case "granted in part, then the rest":
                check.Approve(
                    SecondReviewer, "Tomasz Lewandowski", "The extract came.", Now.AddDays(-1), Now.AddDays(300));
                break;

            case "withdrawn" or "withdrawn and appealed" or "granted in part and withdrawn":
                check.Revoke(SecondReviewer, "Tomasz Lewandowski", "Struck off.", Now.AddDays(-1));
                break;

            case "granted and to be checked again":
                check.RequireReverification("The rules changed.", Now.AddDays(-1));
                break;
        }

        if (history.EndsWith("appealed", StringComparison.Ordinal))
        {
            check.MarkAppealed(Now);
        }

        return check;
    }

    private static TrustProfile ProfileWith(string about)
    {
        var profile = TrustProfile.Open(Member, Now.AddDays(-90));
        profile.RecordGrant(VerificationType.Diaspora, "GB", Now.AddDays(-80));
        profile.RecordGrant(VerificationType.Country, "GB", Now.AddDays(-80));

        switch (about)
        {
            case "a violation":
                profile.RecordViolation("An advert was removed.", Now);
                break;

            case "two warnings" or "two warnings and an open appeal":
                profile.RecordWarning("Harassment.", Now);
                profile.RecordWarning("Harassment again.", Now);
                break;

            case "three upheld spam reports":
                profile.RecordSpamReport(Now);
                profile.RecordSpamReport(Now);
                profile.RecordSpamReport(Now);
                break;

            case "a suspension":
                profile.Suspend("Three strikes.", Now);
                break;
        }

        if (about.EndsWith("an open appeal", StringComparison.Ordinal))
        {
            profile.AppealOpened(Now);
        }

        return profile;
    }

    private static ModerationItem NewCase() =>
        ModerationItem.OpenForReports(
            ModerationContentTypes.Job, ModerationAreas.Jobs, Guid.NewGuid(), UserId.New(), "Care Assistant", Now);

    private static ModerationItem CaseReportedBy(params UserId[] reporters)
    {
        var item = NewCase();

        for (var index = 0; index < reporters.Length; index++)
        {
            AddReport(item, reporters[index], Guid.NewGuid(), $"Said {index + 1}.");
        }

        return item;
    }

    private static bool AddReport(ModerationItem item, UserId reporter, Guid moduleReport, string? detail = null) =>
        item.AddReport(
            reporter, ModerationReasonCode.FraudOrScam, "FeeRequested", detail, "jobs", moduleReport, Now);
}
