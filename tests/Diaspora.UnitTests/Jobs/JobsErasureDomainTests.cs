using Diaspora.Modules.Jobs.Domain.Applications;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Events;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Interviews;
using Diaspora.Modules.Jobs.Domain.Offers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Jobs.Domain.Reports;
using Diaspora.Modules.Jobs.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Jobs.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Jobs;

/// <summary>
/// What an erasure asks of the Jobs aggregates — 22 Dec 2026, PR 5a: what each forgets and what it keeps, that a
/// second time finds nothing left to forget, and what its endings say to whoever has to be told.
/// </summary>
public sealed class JobsErasureDomainTests
{
    private const string Erased = "Deleted member";

    private static readonly DateTimeOffset Now = JobFixtures.Now;

    // ── The employer and its jobs ────────────────────────────────────────────────────────────

    [Fact]
    public void A_company_keeps_its_name_and_words_and_loses_what_reaches_or_registers_its_owner()
    {
        var employer = Employer(EmployerOrganizationType.Company);
        employer.HoldsOwnersDetails.Should().BeTrue();

        employer.ForgetOwner();

        employer.HoldsOwnersDetails.Should().BeFalse("the next run has nothing left to do");
        employer.Identity.DisplayName.Should().Be("Mensah Care");
        employer.Identity.LegalName.Should().BeNull();
        employer.Identity.RegistrationNumber.Should().BeNull();
        employer.Contact.Should().Be(CompanyContact.Empty);
        employer.Description.Should().Be("Care, since 2019.");
        employer.Branding.LogoMediaId.Should().NotBeNull();
        employer.Slug.Value.Should().Be("charite-berlin");
        employer.Members.Should().ContainSingle("an employer always has an owner, and this one's account is anonymised");
    }

    [Fact]
    public void An_employer_that_is_a_person_loses_the_name_the_words_and_the_pictures_as_well()
    {
        var employer = Employer(EmployerOrganizationType.Individual);

        employer.ForgetOwner();

        employer.HoldsOwnersDetails.Should().BeFalse();
        employer.Identity.DisplayName.Should().Be(EmployerProfile.ForgottenName);
        employer.Identity.OrganizationType.Should().Be(EmployerOrganizationType.Individual);
        employer.Description.Should().BeNull();
        employer.Branding.Should().Be(EmployerBranding.Empty);
        employer.HiringRegions.Should().BeEmpty();
        employer.Slug.Value.Should().Be($"closed-{employer.Id.Value:N}", "it was made from the name, and has to stay unique");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_job_keeps_its_title_and_only_a_persons_loses_its_words(bool ofAPerson)
    {
        var posting = JobFixtures.Posting();
        posting.SetCoordinates(52.52, 13.37).IsSuccess.Should().BeTrue();
        posting.HoldsOwnersDetails(ofAPerson).Should().BeTrue();

        posting.ForgetOwner(ofAPerson);

        posting.HoldsOwnersDetails(ofAPerson).Should().BeFalse();
        posting.Title.Value.Should().Be("Registered Nurse", "an application holds no copy of it");
        posting.Latitude.Should().BeNull();
        posting.Longitude.Should().BeNull();
        posting.Location.CityName.Should().Be("Berlin");
        posting.Description.Body.Should().Be(
            ofAPerson ? JobPosting.ForgottenDescription : "Ward nursing on a busy acute unit.");
        posting.Slug.Value.Should().Be(ofAPerson ? $"closed-{posting.Id.Value:N}" : "registered-nurse-berlin");
    }

    /// <summary>
    /// A check that was refused leaves a sentence about whoever ran it. It goes from a company as well, and from a page
    /// with nothing else left to clear; Trust's case goes with it, so an answer that arrives late finds nothing.
    /// </summary>
    [Theory]
    [InlineData(EmployerOrganizationType.Company)]
    [InlineData(EmployerOrganizationType.Individual)]
    public void What_a_reviewer_wrote_goes_from_an_employer_and_from_its_job(EmployerOrganizationType type)
    {
        const string reason = "The licence is somebody else's.";
        var ofAPerson = type == EmployerOrganizationType.Individual;
        var owner = JobFixtures.NewUserId();
        var verification = Guid.NewGuid();

        var employer = Employer(type);
        employer.ForgetOwner();
        employer.SubmitForVerification(Now, owner, verification).IsSuccess.Should().BeTrue();
        employer.ApplyVerificationDecision(JobVerificationState.Rejected, verification, badge: null, reason, Now.AddMinutes(1))
            .IsSuccess.Should().BeTrue();
        employer.HoldsOwnersDetails.Should().BeTrue();
        var revision = employer.Revision;

        employer.ForgetOwner();

        employer.TrustMark.Should().Be(JobTrustMark.None);
        employer.Revision.Should().BeGreaterThan(revision, "an answer that is being written down meanwhile must not land on top");
        employer.HoldsOwnersDetails.Should().BeFalse("the next run has nothing left to do");

        var posting = JobFixtures.Posting();
        posting.Publish(Now).IsSuccess.Should().BeTrue();
        posting.ForgetOwner(ofAPerson);
        posting.SubmitForVerification(Now, owner, verification).IsSuccess.Should().BeTrue();
        posting.ApplyVerificationDecision(JobVerificationState.Rejected, verification, badge: null, reason, Now.AddMinutes(1))
            .IsSuccess.Should().BeTrue();
        posting.HoldsOwnersDetails(ofAPerson).Should().BeTrue();
        revision = posting.Revision;

        posting.ForgetOwner(ofAPerson);

        posting.TrustMark.Should().Be(JobTrustMark.None);
        posting.Revision.Should().BeGreaterThan(revision);
        posting.HoldsOwnersDetails(ofAPerson).Should().BeFalse();
    }

    // ── The application ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_application_that_ends_with_its_employer_says_so_and_an_ordinary_rejection_does_not()
    {
        var closed = JobFixtures.Application();
        closed.EndWithEmployer(Now, "The employer closed their account.").IsSuccess.Should().BeTrue();

        closed.Status.Should().Be(ApplicationStatus.Rejected);
        closed.DecisionReason.Should().Be("The employer closed their account.");
        Raised<JobApplicationStatusChangedDomainEvent>(closed.DomainEvents).EmployerClosed.Should().BeTrue();

        var refused = JobFixtures.Application();
        refused.MoveTo(ApplicationStatus.Rejected, Now, JobFixtures.NewUserId(), "Not this time.").IsSuccess.Should().BeTrue();
        Raised<JobApplicationStatusChangedDomainEvent>(refused.DomainEvents).EmployerClosed.Should().BeFalse();
    }

    [Fact]
    public void What_the_employer_wrote_for_itself_goes_and_what_it_told_the_candidate_stays()
    {
        var application = JobFixtures.Application();
        var recruiter = JobFixtures.NewUserId();
        application.MoveTo(ApplicationStatus.UnderReview, Now, recruiter, "Seems nervous.", reasonVisibleToCandidate: false);
        application.AddNote(Guid.NewGuid(), recruiter, "Call her brother.", Now).IsSuccess.Should().BeTrue();
        application.MoveTo(ApplicationStatus.Rejected, Now, recruiter, "We need a licence.");
        application.EmployerNoteCount.Should().Be(2);

        application.ForgetEmployerNotes();

        application.EmployerNoteCount.Should().Be(0);
        application.History.Should().HaveCount(4, "every step the application went through stays");
        application.CandidateVisibleHistory.Select(entry => entry.Note).OfType<string>().Should().Equal("We need a licence.");
        application.DecisionReason.Should().Be("We need a licence.");
    }

    // ── The interview ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_erased_interviewer_keeps_the_seat_and_nobody_else_loses_their_name()
    {
        var member = JobFixtures.NewUserId();
        var interview = Interview(member);
        interview.NamesInterviewer(member, Erased).Should().BeTrue();

        interview.ForgetInterviewer(member, Erased);

        interview.NamesInterviewer(member, Erased).Should().BeFalse();
        interview.Participants.Select(row => (row.Name, row.Role)).Should().Equal(
            (Erased, "Manager"), ("Her sister", "Nurse"), ("Kofi Boateng", "Partner"));
        interview.Schedule.LocationAddress.Should().NotBeNull("the interview goes ahead");
    }

    /// <summary>
    /// A name on the panel with no account behind it was typed by whoever arranged the interview, and may be theirs.
    /// Another member's is another member's.
    /// </summary>
    [Fact]
    public void An_interview_whose_employer_has_gone_says_when_it_was_and_not_where_or_who_held_it()
    {
        var owner = JobFixtures.NewUserId();
        var interview = Interview(owner);
        interview.HoldsDetailsOf(owner, Erased).Should().BeTrue();

        interview.ForgetEmployer(owner, Erased);

        interview.HoldsDetailsOf(owner, Erased).Should().BeFalse();
        interview.Title.Should().BeNull();
        interview.Schedule.HasDirections.Should().BeFalse();
        interview.Schedule.ScheduledAt.Should().Be(Now.AddDays(3));
        interview.Schedule.Mode.Should().Be(InterviewMode.OnSite);
        interview.Participants.Select(row => row.Name).Should().Equal(Erased, Erased, "Kofi Boateng");
    }

    /// <summary>The candidate is told, and reads the reason; the panel's notes used to be given to them as it.</summary>
    [Fact]
    public void A_cancelled_interview_gives_the_candidate_their_reason_and_keeps_the_panels_own()
    {
        var owner = JobFixtures.NewUserId();
        var interview = Interview(owner);

        interview.RecordOutcome(
            InterviewOutcome.Cancelled, "He sounded drunk.", "We have to move this to January.", Now, owner)
            .IsSuccess.Should().BeTrue();

        interview.IsCancelled.Should().BeTrue();
        interview.CancellationReason.Should().Be("We have to move this to January.");
        interview.Feedback.Should().Be("He sounded drunk.");

        var raised = Raised<InterviewCancelledDomainEvent>(interview.DomainEvents);
        raised.Reason.Should().Be("We have to move this to January.");
        raised.PostingId.Should().Be(interview.PostingId);
        raised.EmployerId.Should().Be(interview.EmployerId);
    }

    // ── The offer ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Only_an_offer_the_candidate_could_still_answer_was_theirs_to_lose()
    {
        var draft = Offer();
        draft.Withdraw(null, Now).IsSuccess.Should().BeTrue();
        Raised<OfferAnsweredDomainEvent>(draft.DomainEvents).WasOpen.Should().BeFalse("they were never sent it");

        var open = Offer();
        open.Extend(Now).IsSuccess.Should().BeTrue();
        open.Withdraw(null, Now.AddDays(1)).IsSuccess.Should().BeTrue();
        Raised<OfferAnsweredDomainEvent>(open.DomainEvents).WasOpen.Should().BeTrue();

        var lapsed = Offer();
        lapsed.Extend(Now).IsSuccess.Should().BeTrue();
        lapsed.Withdraw(null, Now.AddDays(30)).IsSuccess.Should().BeTrue();
        Raised<OfferAnsweredDomainEvent>(lapsed.DomainEvents).WasOpen.Should().BeFalse("its deadline had passed");
    }

    // ── The report ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_report_whose_reporter_has_gone_keeps_every_word_and_credits_nobody()
    {
        var report = Report();
        report.ForgetReporter();

        report.IsReporterForgotten.Should().BeTrue();
        report.Detail.Should().Be("They asked for £50.");
        report.Reason.Should().Be(JobReportReason.FeeRequested);

        report.Resolve(JobFixtures.NewUserId(), upheld: true, "Removed.", Now).IsSuccess.Should().BeTrue();
        report.Status.Should().Be(JobReportStatus.Upheld);
        report.DomainEvents.OfType<JobReportUpheldDomainEvent>().Should().BeEmpty(
            "Trust pays whoever filed it, and this identifier is nobody's");

        var living = Report();
        living.Resolve(JobFixtures.NewUserId(), upheld: true, "Removed.", Now).IsSuccess.Should().BeTrue();
        living.DomainEvents.OfType<JobReportUpheldDomainEvent>().Should().ContainSingle();
    }

    // ── Builders ─────────────────────────────────────────────────────────────────────────────

    private static EmployerProfile Employer(EmployerOrganizationType type)
    {
        var employer = JobFixtures.Employer(displayName: "Mensah Care", type: type);

        employer.UpdateProfile(
            CompanyIdentity.Create("Mensah Care", "Ama Mensah", "GB-123456", type).Value,
            CompanyContact.Create("ama@example.com", "+233201234567", "https://mensah.example", null).Value,
            EmployerBranding.Create(Guid.NewGuid(), Guid.NewGuid(), "We care").Value,
            "Care, since 2019.",
            "GB",
            baseRevision: null).IsSuccess.Should().BeTrue();
        employer.SetHiringRegions(
            [new EmployerHiringRegionDraft { CountryCode = "GB" }], baseRevision: null).IsSuccess.Should().BeTrue();

        return employer;
    }

    private static Interview Interview(UserId member) =>
        Diaspora.Modules.Jobs.Domain.Interviews.Interview.Arrange(
            InterviewId.New(),
            JobFixtures.NewApplicationId(),
            JobPostingId.New(),
            JobFixtures.NewEmployerId(),
            JobFixtures.NewCandidateId(),
            InterviewSchedule.Create(
                Now.AddDays(3), 45, InterviewMode.OnSite, Now, "Europe/London", "14 Rye Lane", instructions: "Ring the bell.").Value,
            roundNumber: 1,
            title: "With Ama",
            [
                new InterviewParticipantDraft { Name = "Ama Mensah", Role = "Manager", UserId = member.Value },
                new InterviewParticipantDraft { Name = "Her sister", Role = "Nurse" },
                new InterviewParticipantDraft { Name = "Kofi Boateng", Role = "Partner", UserId = Guid.NewGuid() }
            ],
            Now).Value;

    private static JobOffer Offer() =>
        JobOffer.Draft(
            JobOfferId.New(),
            JobFixtures.NewApplicationId(),
            JobPostingId.New(),
            JobFixtures.NewEmployerId(),
            JobFixtures.NewCandidateId(),
            OfferTerms.Create(32_000m, "GBP", SalaryPeriod.Yearly, Now.AddDays(10), Now).Value,
            Now).Value;

    private static JobReport Report() =>
        JobReport.File(
            JobReportId.New(),
            JobPostingId.New(),
            JobFixtures.NewEmployerId(),
            JobFixtures.NewUserId(),
            JobReportReason.FeeRequested,
            "They asked for £50.",
            Now).Value;

    private static T Raised<T>(IEnumerable<object> events) => events.OfType<T>().Should().ContainSingle().Subject;
}
