using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Moderation.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Jobs.Domain.Alerts;
using Diaspora.Modules.Jobs.Domain.Analytics;
using Diaspora.Modules.Jobs.Domain.Applications;
using Diaspora.Modules.Jobs.Domain.Candidates;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Interviews;
using Diaspora.Modules.Jobs.Domain.Offers;
using Diaspora.Modules.Jobs.Domain.Pipelines;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Jobs.Domain.Reports;
using Diaspora.Modules.Jobs.Domain.Resumes;
using Diaspora.Modules.Jobs.Domain.Saved;
using Diaspora.Modules.Jobs.Domain.ValueObjects;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.Platform.Messaging.Outbox.Model;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Jobs, on both sides of it — 22 Dec 2026, PR 5a.
/// <para>
/// Somebody looking for work leaves nothing behind, and the employers waiting for them are told. An employer only
/// the member ran closes with its jobs, everybody who applied is told, and what they applied to still opens from
/// their own list: it says what the job was, and nothing about how to reach whoever offered it.
/// </para>
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class JobsPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Jobs";
    private const string Root = "/api/v1/jobs";
    private const string ClosedReason = "The employer closed their account.";
    private const string Phone = "+233201234567";
    private const string Address = "14 Rye Lane, London";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
    [
        "employers only you ran that other people applied to", "jobs other people applied to",
        "employers you own that other people help run", "employers and jobs under review",
        "jobs you posted for an employer you shared", "notes you wrote about applicants for an employer you shared",
        "moderation notes you wrote about jobs"
    ];

    public JobsPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Looking for work ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_looking_for_work_leaves_nothing_behind_and_the_employers_are_told()
    {
        var member = await PersonAsync();
        var employer = await PersonAsync();
        var rival = await PersonAsync();
        var kiteLabs = await EmployerAsync(employer, "Kite Labs");

        // Three applications: one with an interview still to come, one with an offer still open, one turned down.
        var interviewed = await JobAsync(employer, kiteLabs, "Night nurse");
        var offered = await JobAsync(employer, kiteLabs, "Ward clerk");
        var refused = await JobAsync(employer, kiteLabs, "Porter");

        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/candidate/profile", new { headline = "Registered nurse, 8 years", countryCode = "NG" }, JsonOptions));

        // The CV is theirs. The certificate names a file somebody else uploaded, as any app could send.
        var cv = await UploadAsync(member, "Ama Mensah CV.png");
        var notTheirs = await UploadAsync(rival, "somebody else's.png");
        var first = await ApplyAsync(member, interviewed, new[]
        {
            new { kind = "Resume", mediaId = cv, fileName = "Ama Mensah CV.png" },
            new { kind = "Certificate", mediaId = notTheirs, fileName = "certificate.png" }
        });
        var second = await ApplyAsync(member, offered);
        var third = await ApplyAsync(member, refused);
        var rivals = await ApplyAsync(rival, interviewed);

        await DecideAsync(employer, first, "UnderReview");
        await InterviewAsync(employer, first, DateTimeOffset.UtcNow.AddDays(6));
        await DecideAsync(employer, second, "Shortlisted");
        await OfferAsync(employer, second);
        await DecideAsync(employer, third, "Rejected", "We filled it.");
        await DataAsync(await member.Client.PutAsJsonAsync(
            $"{Root}/{refused}/save", new { note = "Near my sister" }, JsonOptions));
        await SeedCvAndAlertAsync(member);
        await Factory.DrainOutboxAsync();

        (await PostingAsync(interviewed)).Engagement.ApplicationCount.Should().Be(2);
        (await PostingAsync(refused)).Engagement.SaveCount.Should().Be(1);
        var files = await FilesAsync(cv, notTheirs);

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        var footprint = await Factory.FootprintAsync(member.Id);
        var told = await NoticesAsync(employer.Id);

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("work profile").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("CVs").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("job applications").Should().Be((ErasureOutcome.Deleted, 3));
        preview.Outcome("job interviews").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("job offers you received").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("saved jobs").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("job alerts").Should().Be((ErasureOutcome.Deleted, 1));

        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        // Nothing of theirs is left, deleted rows included, and nothing of anybody else's is missing.
        (await HeldAsCandidateAsync(member.Id)).Should().Be(0);
        (await ExistAsync(files[cv])).Should().BeFalse("the CV went with the application that brought it");
        (await ExistAsync(files[notTheirs])).Should().BeTrue("a file somebody else uploaded is somebody else's, whatever a row says");
        (await ApplicationAsync(rivals)).Status.Should().Be(ApplicationStatus.Submitted);

        // The counts are settled: once for each application, whatever had become of it.
        (await PostingAsync(interviewed)).Engagement.ApplicationCount.Should().Be(1);
        (await PostingAsync(offered)).Engagement.ApplicationCount.Should().Be(0);
        (await PostingAsync(refused)).Engagement.Should().Match<JobEngagement>(row =>
            row.ApplicationCount == 0 && row.SaveCount == 0);

        // The employer hears of what was still open, by the job and never by the candidate.
        await Factory.DrainOutboxAsync();

        var news = (await NoticesAsync(employer.Id)).Except(told).ToList();
        news.Select(notice => (notice.Title, notice.Body)).Should().BeEquivalentTo(
        [
            ("Application withdrawn", "A candidate has withdrawn their application for Night nurse."),
            ("Application withdrawn", "A candidate has withdrawn their application for Ward clerk."),
            ("Interview cancelled", news.Single(notice => notice.Title == "Interview cancelled").Body)
        ]);
        news.Single(notice => notice.Title == "Interview cancelled").Body.Should()
            .StartWith("A candidate for Night nurse has cancelled their interview on ").And.EndWith(", your local time.");
        news.Should().OnlyContain(notice => notice.Route == "/job/hiring");

        // And nothing those events reached wrote about the member.
        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);

        (await Factory.EraseModuleAsync(Module, member.Id)).ShouldHoldNothing();
    }

    // ── Hiring, alone ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_employer_only_they_ran_closes_and_everybody_who_applied_is_told_and_can_still_read_it()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();
        var ben = await PersonAsync();
        var cal = await PersonAsync();
        var stranger = await PersonAsync();

        var logo = await UploadAsync(member, "logo.png");
        var company = await EmployerAsync(member, "Mensah Care", logo: logo);
        var applied = await JobAsync(member, company, "Night nurse");
        var unwanted = await JobAsync(member, company, "Day nurse");
        await JobAsync(member, company, "Weekend nurse", publish: false);

        // One waiting for an interview, with a note about her; one with an offer open; one turned down long since.
        // Ana has saved the one nobody applied to as well, which her application's profile lets her do.
        var anas = await ApplyAsync(ana, applied);
        await DataAsync(await ana.Client.PutAsJsonAsync($"{Root}/{unwanted}/save", new { note = "Maybe" }, JsonOptions));
        await DecideAsync(member, anas, "UnderReview", "Seems nervous on the phone.", visible: false);
        await InterviewAsync(member, anas, DateTimeOffset.UtcNow.AddDays(6), title: "With Ama", participants:
        [
            new { name = "Ama Mensah", role = "Manager", userId = (Guid?)member.Id },
            new { name = "Ama's sister", role = "Nurse", userId = (Guid?)null }
        ]);
        var bens = await ApplyAsync(ben, applied);
        await DecideAsync(member, bens, "Shortlisted");
        await OfferAsync(member, bens);
        var cals = await ApplyAsync(cal, applied);
        await DecideAsync(member, cals, "Rejected", "We need somebody with a licence.");
        await Factory.DrainOutboxAsync();

        var files = await FilesAsync(logo);
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        var footprint = await Factory.FootprintAsync(member.Id);
        var before = (Ana: await NoticesAsync(ana.Id), Ben: await NoticesAsync(ben.Id), Cal: await NoticesAsync(cal.Id));
        before.Ana.Should().Contain(notice => notice.IsWaiting, "a reminder is waiting for the day before the interview");

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("employers only you ran that other people applied to").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("jobs other people applied to").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("jobs nobody else applied to").Should().Be((ErasureOutcome.Deleted, 2), "the open one and the draft");
        preview.Outcome("employers only you ran that nobody applied to").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("your details on those employers, their jobs and interviews").Should().Be((ErasureOutcome.Anonymized, 3));
        preview.Outcome("notes and interview feedback about people who applied to you").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        // Its last step. Until the account is closed, everything of theirs is out of sight whatever became of it.
        await Factory.EraseAccountAsync(member.Id);

        // What nobody applied to is gone, with everything that hung off it.
        (await Factory.ReadAsync(db => db.Set<JobPosting>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.EmployerId == EmployerProfileId.From(company))
                .Select(row => row.Id)
                .ToListAsync()))
            .Should().Equal(JobPostingId.From(applied));
        var gone = JobPostingId.From(unwanted);
        (await Factory.ReadAsync(db => db.Set<HiringPipeline>().CountAsync(row => row.PostingId == gone))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<JobAnalytics>().CountAsync(row => row.PostingId == gone))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<SavedJob>().CountAsync(row => row.PostingId == gone))).Should().Be(0);

        // The company is closed. Its name stays on what people applied to, with nothing that reaches the member.
        var closed = await EmployerAsync(company);
        closed.Status.Should().Be(EmployerStatus.Closed);
        closed.Identity.DisplayName.Should().Be("Mensah Care");
        closed.Identity.LegalName.Should().BeNull();
        closed.Identity.RegistrationNumber.Should().BeNull();
        closed.Contact.Should().Be(CompanyContact.Empty);
        closed.Branding.LogoMediaId.Should().Be(logo);
        (await ExistAsync(files[logo])).Should().BeTrue("a company keeps its picture");

        var kept = await PostingAsync(applied);
        kept.Status.Should().Be(JobStatus.Archived);
        kept.ClosureReason.Should().Be(ClosedReason);
        kept.Latitude.Should().BeNull();
        kept.Longitude.Should().BeNull();
        kept.Description.Body.Should().StartWith("A Night nurse role");

        // Ana's application is over, and says why. What was written about her for the employer's own use is gone.
        var ended = await ApplicationAsync(anas);
        ended.Status.Should().Be(ApplicationStatus.Rejected);
        ended.DecisionReason.Should().Be(ClosedReason);
        ended.EmployerNoteCount.Should().Be(0);

        // She can still open what she applied to, from her own list; somebody who did not apply cannot.
        var row = (await GetAsync(ana, $"{Root}/applications/")).GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        row.GetProperty("jobTitle").GetString().Should().Be("Night nurse");
        row.GetProperty("employerName").GetString().Should().Be("Mensah Care");
        row.GetProperty("status").GetString().Should().Be("Rejected");

        var job = await GetAsync(ana, $"{Root}/{applied}");
        job.GetProperty("title").GetString().Should().Be("Night nurse");
        job.GetProperty("closureReason").GetString().Should().Be(ClosedReason);
        job.GetProperty("canApply").GetBoolean().Should().BeFalse();
        (await stranger.Client.GetAsync($"{Root}/{applied}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var interview = (await GetAsync(ana, $"{Root}/applications/{anas}/interviews")).EnumerateArray().Single();
        interview.GetProperty("isCancelled").GetBoolean().Should().BeTrue();
        interview.GetProperty("cancellationReason").GetString().Should().Be(ClosedReason);
        interview.GetProperty("participants").EnumerateArray().Select(row => row.GetProperty("name").GetString())
            .Should().Equal("Deleted member", "Deleted member");
        interview.GetRawText().Should().NotContain(Address).And.NotContain("With Ama");

        var offer = (await GetAsync(ben, $"{Root}/applications/{bens}/offers")).EnumerateArray().Single();
        offer.GetProperty("status").GetString().Should().Be("Withdrawn");
        offer.GetProperty("responseReason").GetString().Should().Be(ClosedReason);

        // They were told, once for each thing that ended; the one turned down long since was not.
        await Factory.DrainOutboxAsync();

        var anasNews = (await NoticesAsync(ana.Id)).Except(before.Ana).ToList();
        anasNews.Where(notice => !notice.IsCalledOff).Select(notice => notice.Title)
            .Should().BeEquivalentTo("Interview cancelled", "Your application has ended");
        anasNews.Single(notice => notice.Title == "Interview cancelled").Body.Should()
            .StartWith("Your interview for Night nurse on ")
            .And.EndWith(", your local time, has been cancelled. You do not need to attend.");
        anasNews.Single(notice => notice.Title == "Your application has ended").Body.Should().Be(
            "The employer behind Night nurse has closed their account, so nobody can answer your application. "
            + "It was not a decision about you.");
        (await NoticesAsync(ana.Id)).Should().NotContain(notice => notice.IsWaiting,
            "nobody is reminded of an interview that is off");

        (await NoticesAsync(ben.Id)).Except(before.Ben).Where(notice => !notice.IsCalledOff).Select(notice => (notice.Title, notice.Body))
            .Should().BeEquivalentTo(
            [
                ("Offer withdrawn", "The offer for Night nurse has been withdrawn, so you can no longer accept it."),
                ("Your application has ended",
                    "The employer behind Night nurse has closed their account, so nobody can answer your application. "
                    + "It was not a decision about you.")
            ]);
        (await NoticesAsync(cal.Id)).Should().Equal(before.Cal);
        (await ApplicationAsync(cals)).DecisionReason.Should().Be("We need somebody with a licence.");

        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);

        var again = await Factory.EraseModuleAsync(Module, member.Id);
        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
        again.Outcome("jobs other people applied to").Should().Be((ErasureOutcome.Retained, 1));
        again.Outcome("employers only you ran that other people applied to").Should().Be((ErasureOutcome.Retained, 1));
    }

    [Fact]
    public async Task An_employer_that_is_a_person_loses_its_name_words_and_pictures_and_one_nobody_applied_to_goes()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();

        var portrait = await UploadAsync(member, "me.png");
        var household = await EmployerAsync(member, "Ama Mensah", type: "Individual", logo: portrait);
        var nanny = await JobAsync(member, household, "Nanny");
        await ApplyAsync(ana, nanny);

        var idle = await EmployerAsync(member, "Mensah Trading");
        var unwanted = await JobAsync(member, idle, "Shop assistant");
        await ReportAsync(ana, nanny, "The pay is below the minimum.");
        await ReportAsync(ana, unwanted, "They ask for a deposit.");
        await Factory.DrainOutboxAsync();

        var files = await FilesAsync(portrait);
        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("employers only you ran that nobody applied to").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("employers only you ran that other people applied to").Should().Be((ErasureOutcome.Retained, 1));

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        (await Factory.ReadAsync(db => db.Set<EmployerProfile>().IgnoreQueryFilters()
            .CountAsync(row => row.Id == EmployerProfileId.From(idle)))).Should().Be(0);

        // What was reported about a job of theirs is found through the employer, a year later. With that gone nothing
        // could find it, so it goes too, and Trust has the same with its case (23 Dec 2026).
        (await Factory.ReadAsync(db => db.Set<JobReport>().AsNoTracking()
                .Where(row => row.PostingId == JobPostingId.From(nanny) || row.PostingId == JobPostingId.From(unwanted))
                .Select(row => row.PostingId)
                .ToListAsync()))
            .Should().Equal(JobPostingId.From(nanny));

        var person = await EmployerAsync(household);
        person.Identity.DisplayName.Should().Be("Closed employer");
        person.Slug.Value.Should().Be($"closed-{household:N}");
        person.Description.Should().BeNull();
        person.Branding.Should().Be(EmployerBranding.Empty);
        person.Contact.Should().Be(CompanyContact.Empty);
        (await ExistAsync(files[portrait])).Should().BeFalse();

        var job = await GetAsync(ana, $"{Root}/{nanny}");
        job.GetProperty("title").GetString().Should().Be("Nanny");
        job.GetProperty("description").GetString().Should().Be(ClosedReason);
        job.GetProperty("slug").GetString().Should().Be($"closed-{nanny:N}");
        job.GetRawText().Should().NotContain("Mensah");

        (await GetAsync(ana, $"{Root}/applications/")).GetRawText().Should().Contain("Closed employer").And.NotContain("Mensah");

        (await Factory.EraseModuleAsync(Module, member.Id))
            .Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
    }

    /// <summary>
    /// What a reviewer wrote was for whoever ran the employer, and is often about them. A company keeps its name and
    /// words for the people who applied, and not that; an answer from Trust that arrives afterwards finds neither.
    /// </summary>
    [Fact]
    public async Task What_a_reviewer_wrote_about_an_employer_and_its_job_goes_and_a_late_answer_changes_nothing()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();

        var company = await EmployerAsync(member, "Mensah Care");
        var nurse = await JobAsync(member, company, "Night nurse");
        await ApplyAsync(ana, nurse);

        var (ofCompany, ofJob) = (Guid.NewGuid(), Guid.NewGuid());
        var asked = DateTimeOffset.UtcNow.AddHours(-2);
        var owner = UserId.From(member.Id);

        await WithEmployerAsync(company, employer =>
        {
            employer.SubmitForVerification(asked, owner, ofCompany).IsSuccess.Should().BeTrue();
            employer.ApplyVerificationDecision(
                    JobVerificationState.Rejected, ofCompany, badge: null, "The licence is somebody else's.", asked.AddHours(1))
                .IsSuccess.Should().BeTrue();
        });
        await WithPostingAsync(nurse, posting =>
        {
            posting.SubmitForVerification(asked, owner, ofJob).IsSuccess.Should().BeTrue();
            posting.ApplyVerificationDecision(
                    JobVerificationState.Rejected, ofJob, badge: null, "Nobody at that address knows of it.", asked.AddHours(1))
                .IsSuccess.Should().BeTrue();
        });
        await Factory.DrainOutboxAsync();

        (await Factory.ExportModuleAsync(Module, member.Id)).AllValues().Should().Contain(
            ["The licence is somebody else's.", "Nobody at that address knows of it."], "whoever it is about can take along what goes");

        (await Factory.PreviewModuleAsync(Module, member.Id))
            .ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        await Factory.PublishFactsAsync(
            [.. new[] { ofCompany, ofJob }.Select(verification => new VerificationApprovedIntegrationEvent
            {
                VerificationId = verification,
                UserId = member.Id,
                VerificationType = "Employer",
                Partial = false,
                ApprovedAt = DateTimeOffset.UtcNow
            })]);
        await Factory.DrainOutboxAsync();

        (await EmployerAsync(company)).TrustMark.Should().Be(JobTrustMark.None);
        (await PostingAsync(nurse)).TrustMark.Should().Be(JobTrustMark.None);
        (await EmployerAsync(company)).Identity.DisplayName.Should().Be("Mensah Care");
    }

    /// <summary>
    /// What a reviewer wrote about a job is often about whoever runs the employer. Somebody who posted it for them
    /// gets the job back, and not that.
    /// </summary>
    [Fact]
    public async Task Whoever_posted_a_job_for_somebody_elses_employer_is_not_given_what_a_reviewer_wrote_about_it()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();

        var employer = await EmployerAsync(owner, "Kite Labs");
        await WithEmployerAsync(employer, row =>
            row.AddMember(UserId.From(member.Id), EmployerMemberRole.Recruiter, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        var job = await JobAsync(member, employer, "Developer");

        var check = Guid.NewGuid();
        var asked = DateTimeOffset.UtcNow.AddHours(-2);
        await WithPostingAsync(job, posting =>
        {
            posting.SubmitForVerification(asked, UserId.From(owner.Id), check).IsSuccess.Should().BeTrue();
            posting.ApplyVerificationDecision(
                    JobVerificationState.Rejected, check, badge: null, "Nobody at that address knows of it.", asked.AddHours(1))
                .IsSuccess.Should().BeTrue();
        });

        (await Factory.ExportModuleAsync(Module, member.Id)).AllValues()
            .Should().Contain("Developer").And.NotContain("Nobody at that address knows of it.");
    }

    // ── Hiring, with others ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_employer_other_people_run_carries_on_without_them()
    {
        var member = await PersonAsync();
        var partner = await PersonAsync();
        var ana = await PersonAsync();

        var shared = await EmployerAsync(member, "Kite Labs");
        await WithEmployerAsync(shared, employer =>
            employer.AddMember(UserId.From(partner.Id), EmployerMemberRole.Owner, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        var job = await JobAsync(member, shared, "Developer");
        var application = await ApplyAsync(ana, job);
        await DecideAsync(member, application, "UnderReview", "Good portfolio.", visible: false);
        var interview = await InterviewAsync(member, application, DateTimeOffset.UtcNow.AddDays(6), participants:
        [
            new { name = "Ama Mensah", role = "Lead", userId = (Guid?)member.Id },
            new { name = "Kofi Boateng", role = "Partner", userId = (Guid?)partner.Id }
        ]);

        // And one whose only owner they are, with a recruiter in it: the account could not be deleted, and yet.
        var caught = await EmployerAsync(member, "Boateng Stores");
        await WithEmployerAsync(caught, employer =>
            employer.AddMember(UserId.From(partner.Id), EmployerMemberRole.Recruiter, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("employer teams you belonged to").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("employers you own that other people help run").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("jobs you posted for an employer you shared").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("notes you wrote about applicants for an employer you shared").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("your name on interviews you held for somebody else's employer").Should().Be((ErasureOutcome.Anonymized, 1));

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        (await EmployerAsync(shared)).Members.Select(row => row.UserId.Value).Should().Equal(partner.Id);
        (await EmployerAsync(shared)).Status.Should().Be(EmployerStatus.Active);
        (await PostingAsync(job)).Status.Should().Be(JobStatus.ReceivingApplications);
        (await ApplicationAsync(application)).EmployerNoteCount.Should().Be(1, "the note is the employer's, which carries on");

        var held = await Factory.ReadAsync(db => db.Set<Interview>().AsNoTracking().SingleAsync(row => row.Id == InterviewId.From(interview)));
        held.IsCancelled.Should().BeFalse();
        held.Participants.Select(row => (row.Name, row.Role)).Should().Equal(("Deleted member", "Lead"), ("Kofi Boateng", "Partner"));

        var refused = await EmployerAsync(caught);
        refused.Status.Should().Be(EmployerStatus.Active);
        refused.Members.Should().HaveCount(2);
        refused.Contact.Phone.Should().Be(Phone);

        (await Factory.EraseModuleAsync(Module, member.Id))
            .Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
    }

    // ── What is kept as it is ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task What_a_moderator_is_looking_at_is_closed_to_applicants_and_otherwise_left()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();

        var employer = await EmployerAsync(member, "Easy Visas");
        var hidden = await JobAsync(member, employer, "Agent");
        var application = await ApplyAsync(ana, hidden);
        var untouched = await JobAsync(member, employer, "Clerk");
        await WithPostingAsync(hidden, posting =>
            posting.Hide("Asks candidates for a fee.", UserId.New(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("employers and jobs under review").Should().Be((ErasureOutcome.Retained, 2));
        preview.Outcome("jobs nobody else applied to").Should().Be((ErasureOutcome.Deleted, 1));

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var evidence = await PostingAsync(hidden);
        evidence.Status.Should().Be(JobStatus.Archived, "nobody is left to answer");
        evidence.Latitude.Should().NotBeNull();
        (await EmployerAsync(employer)).Contact.Phone.Should().Be(Phone, "how to reach them may be what the review is about");
        (await ApplicationAsync(application)).Status.Should().Be(ApplicationStatus.Rejected);
        (await Factory.ReadAsync(db => db.Set<JobPosting>().IgnoreQueryFilters()
            .CountAsync(row => row.Id == JobPostingId.From(untouched)))).Should().Be(0);

        (await Factory.EraseModuleAsync(Module, member.Id))
            .Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
    }

    /// <summary>
    /// One member may report a job once, and a unique index says so: two erased members who reported the same one
    /// must not become the same nobody.
    /// </summary>
    [Fact]
    public async Task A_report_stays_word_for_word_and_no_longer_says_whose_it_is()
    {
        var first = await PersonAsync();
        var second = await PersonAsync();
        var employer = await PersonAsync();
        var job = await JobAsync(employer, await EmployerAsync(employer, "Kite Labs"), "Developer");

        await ReportAsync(first, job, "They asked me for £50 before an interview.");
        await ReportAsync(second, job, "Asked for a fee.");

        var preview = await Factory.PreviewModuleAsync(Module, first.Id);
        preview.Outcome("job reports you filed").Should().Be((ErasureOutcome.Retained, 1));
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, first.Id));
        await Factory.EraseModuleAsync(Module, second.Id);

        var reports = await Factory.ReadAsync(db => db.Set<JobReport>().AsNoTracking()
            .Where(row => row.PostingId == JobPostingId.From(job))
            .ToListAsync());

        reports.Select(row => row.Detail).Should().BeEquivalentTo("They asked me for £50 before an interview.", "Asked for a fee.");
        reports.Should().OnlyContain(row => row.IsReporterForgotten && row.IsOpen);
        reports.Should().OnlyContain(row => row.CreatedBy == null || !row.CreatedBy.Contains(first.Id.ToString())
            && !row.CreatedBy.Contains(second.Id.ToString()));

        (await Factory.EraseModuleAsync(Module, first.Id)).ShouldHoldNothing();

        // The decision comes afterwards. It answers all three, and announces the one that somebody still filed.
        var living = await PersonAsync();
        await ReportAsync(living, job, "Asked me for a fee as well.");
        var ids = await Factory.ReadAsync(db => db.Set<JobReport>().AsNoTracking()
            .Where(row => row.PostingId == JobPostingId.From(job))
            .Select(row => row.Id)
            .ToListAsync());

        await Factory.PublishFactsAsync(new ModerationActionTakenIntegrationEvent
        {
            CaseId = Guid.NewGuid(),
            DecisionId = Guid.NewGuid(),
            ContentType = "job",
            ContentId = job,
            Area = "jobs",
            OwnerUserId = employer.Id,
            Outcome = "Remove",
            ReasonCode = "AsksForFees",
            ReasonLabel = "Asks for fees",
            Note = "Asked three people for a fee.",
            DecidedByUserId = Guid.NewGuid(),
            ModuleReportIds = ids.Select(id => id.Value).ToList(),
            TakenAt = DateTimeOffset.UtcNow
        });
        await Factory.DrainOutboxAsync();

        (await Factory.ReadAsync(db => db.Set<JobReport>().AsNoTracking()
                .Where(row => row.PostingId == JobPostingId.From(job))
                .ToListAsync()))
            .Should().HaveCount(3).And.OnlyContain(row => row.Status == JobReportStatus.Upheld);
        (await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
                .Where(row => row.EventType.Contains("ContentReportUpheld") && row.Payload.Contains(job.ToString()))
                .Select(row => row.Payload)
                .ToListAsync()))
            .Should().ContainSingle("whoever filed one is paid for it, and nobody is paid for the other two")
            .Which.Should().Contain(living.Id.ToString());
    }

    // ── Outside an erasure ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every cancellation and every withdrawal, and not only an erasure's. The candidate reads the reason that was
    /// written for them, and never the note the panel wrote for itself.
    /// </summary>
    [Fact]
    public async Task A_cancelled_interview_and_a_withdrawal_tell_the_other_side_whoever_is_leaving_or_not()
    {
        var employer = await PersonAsync();
        var ana = await PersonAsync();
        var ben = await PersonAsync();
        var job = await JobAsync(employer, await EmployerAsync(employer, "Kite Labs"), "Night nurse");

        var anas = await ApplyAsync(ana, job);
        await DecideAsync(employer, anas, "UnderReview");
        var interview = await InterviewAsync(employer, anas, DateTimeOffset.UtcNow.AddDays(6));
        var bens = await ApplyAsync(ben, job);
        await Factory.DrainOutboxAsync();
        var before = (Ana: await NoticesAsync(ana.Id), Ben: await NoticesAsync(ben.Id));
        before.Ana.Should().Contain(notice => notice.IsWaiting, "a reminder is waiting for the day before");

        await DataAsync(await employer.Client.PostAsJsonAsync(
            $"{Root}/interviews/{interview}/outcome",
            new { outcome = "Cancelled", feedback = "Sounded half asleep.", candidateFeedback = "The ward is closed that week." },
            JsonOptions));
        await DecideAsync(employer, bens, "Rejected", "Not this time.");
        await Factory.DrainOutboxAsync();

        var news = await NoticesAsync(ana.Id);
        news.Except(before.Ana).Where(notice => !notice.IsCalledOff).Should().ContainSingle()
            .Which.Title.Should().Be("Interview cancelled");
        news.Should().NotContain(notice => notice.IsWaiting, "nobody is reminded of an interview that is off");
        news.Should().ContainSingle(notice => notice.Title == "Interview confirmed")
            .Which.IsCalledOff.Should().BeFalse("what they had already been told stays");
        (await NoticesAsync(ben.Id)).Should().Equal(before.Ben, "an ordinary rejection still sends nothing");

        var read = (await GetAsync(ana, $"{Root}/applications/{anas}/interviews")).EnumerateArray().Single();
        read.GetProperty("cancellationReason").GetString().Should().Be("The ward is closed that week.");
        read.GetRawText().Should().NotContain("half asleep");

        // And the other way round.
        var told = await NoticesAsync(employer.Id);
        await DataAsync(await ana.Client.PostAsJsonAsync($"{Root}/applications/{anas}/withdraw", new { }, JsonOptions));
        await Factory.DrainOutboxAsync();

        (await NoticesAsync(employer.Id)).Except(told).Should().ContainSingle()
            .Which.Body.Should().Be("A candidate has withdrawn their application for Night nurse.");
    }

    // ── The export ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Export_gives_back_both_sides_and_withholds_what_was_written_about_applicants()
    {
        var member = await PersonAsync();
        var other = await PersonAsync();
        var ana = await PersonAsync();

        // As somebody looking for work, at somebody else's employer.
        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/candidate/profile", new { headline = "Registered nurse, 8 years", countryCode = "NG" }, JsonOptions));
        var theirJob = await JobAsync(other, await EmployerAsync(other, "Kite Labs"), "Night nurse");
        var application = await ApplyAsync(member, theirJob);
        await DecideAsync(other, application, "UnderReview", "Weak references.", visible: false);
        var interview = await InterviewAsync(other, application, DateTimeOffset.UtcNow.AddDays(6));
        await DataAsync(await other.Client.PostAsJsonAsync(
            $"{Root}/interviews/{interview}/outcome",
            new { outcome = "Passed", feedback = "Panel split two to one.", candidateFeedback = "Clear and calm." }, JsonOptions));
        await DataAsync(await member.Client.PutAsJsonAsync($"{Root}/{theirJob}/save", new { note = "Near my sister" }, JsonOptions));
        await SeedCvAndAlertAsync(member);
        await ReportAsync(member, theirJob, "The salary was not what they said.");

        // As somebody who hires.
        var own = await EmployerAsync(member, "Mensah Care");
        var posted = await JobAsync(member, own, "Day nurse");
        var anas = await ApplyAsync(ana, posted);
        await DecideAsync(member, anas, "UnderReview", "Seems nervous.", visible: false);
        var seat = await InterviewAsync(member, anas, DateTimeOffset.UtcNow.AddDays(9), participants:
        [
            new { name = "Ama Mensah", role = "Matron", userId = (Guid?)member.Id }
        ]);
        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/interviews/{seat}/outcome", new { outcome = "Passed", feedback = "Kind, if slow." }, JsonOptions));
        await OfferAsync(member, anas);
        await Factory.DrainOutboxAsync();

        var sections = await Factory.ExportModuleAsync(Module, member.Id);

        sections.Records("work profile").Should().ContainSingle().Which["headline"].Should().Be("Registered nurse, 8 years");
        sections.Records("CVs").Should().ContainSingle().Which["fileName"].Should().Be("Ama Mensah CV.pdf");
        sections.Records("job alerts").Should().ContainSingle().Which["name"].Should().Be("Nursing in Leeds");
        sections.Records("saved jobs").Should().ContainSingle().Which["note"].Should().Be("Near my sister");
        sections.Records("job reports you filed").Should().ContainSingle()
            .Which["detail"].Should().Be("The salary was not what they said.");

        var applied = sections.Records("job applications").Should().ContainSingle().Subject;
        applied["job"].Should().Be("Night nurse");
        applied["employer"].Should().Be("Kite Labs");
        applied["coverLetter"].Should().Be("I have eight years on acute wards.");
        sections.Records("job interviews").Should().ContainSingle().Which["feedbackToYou"].Should().Be("Clear and calm.");

        var employer = sections.Records("employers you belong to").Should().ContainSingle().Subject;
        employer["name"].Should().Be("Mensah Care");
        employer["phone"].Should().Be(Phone);
        employer["registrationNumber"].Should().Be("GB-123456");
        sections.Records("jobs you posted").Should().ContainSingle().Which["applications"].Should().Be(1);

        var held = sections.Records("interviews you held").Should().ContainSingle().Subject;
        (held["job"], held["yourName"], held["yourRole"]).Should().Be(("Day nurse", "Ama Mensah", "Matron"));
        var made = sections.Records("job offers from employers you own").Should().ContainSingle().Subject;
        (made["job"], made["salary"]).Should().Be(("Day nurse", 32000m));
        made.Should().NotContainKey("answerReason", "what somebody else answered is theirs");

        sections.Where(section => section.WithheldReason != null).Select(section => section.DataSet).Should().Equal(
            "notes and interview feedback about applicants",
            "moderation notes on your jobs",
            "report counts and moderation state of your jobs",
            "moderators' notes on the reports you filed");

        // Neither what was written about them, nor what they wrote about somebody else, nor anybody's identifier.
        sections.AllValues().Should().NotContain(value =>
            value.Contains("Weak references", StringComparison.Ordinal)
            || value.Contains("Panel split", StringComparison.Ordinal)
            || value.Contains("Seems nervous", StringComparison.Ordinal)
            || value.Contains("Kind, if slow", StringComparison.Ordinal)
            || value.Contains(other.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains(ana.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        sections.AllKeys().Should().NotContain(key =>
            key.Contains("stage", StringComparison.OrdinalIgnoreCase)
            || key.Contains("moderation", StringComparison.OrdinalIgnoreCase)
            || key.Contains("resolution", StringComparison.OrdinalIgnoreCase)
            || key.Contains("viewedAt", StringComparison.OrdinalIgnoreCase));

        (await Factory.ExportAccountAsync(member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    /// <summary>An employer with everything on it that reaches whoever runs it.</summary>
    private static async Task<Guid> EmployerAsync(Person owner, string name, string type = "Company", Guid? logo = null)
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync(
                $"{Root}/employers",
                new { displayName = name, organizationType = type, countryCode = "GB", description = $"{name}, since 2019." },
                JsonOptions)))
            .GetProperty("employerId").GetGuid();

        await DataAsync(await owner.Client.PutAsJsonAsync($"{Root}/employers/{id}", new
        {
            displayName = name,
            legalName = "Ama Mensah",
            registrationNumber = "GB-123456",
            organizationType = type,
            countryCode = "GB",
            description = $"{name}, since 2019.",
            contactEmail = "ama@example.com",
            contactPhone = Phone,
            logoMediaId = logo,
            tagline = $"{name} cares"
        }, JsonOptions));

        return id;
    }

    private static async Task<Guid> JobAsync(Person owner, Guid employerId, string title, bool publish = true)
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync($"{Root}/", new
        {
            employerId,
            title,
            description = $"A {title} role, described at enough length to be valid.",
            categoryKey = "healthcare",
            jobType = "FullTime",
            experienceLevel = "Mid",
            countryCode = "GB",
            cityName = "London",
            latitude = 51.4721,
            longitude = -0.0692
        }, JsonOptions))).GetProperty("jobId").GetGuid();

        if (publish)
        {
            await DataAsync(await owner.Client.PostAsJsonAsync($"{Root}/{id}/publish", new { openImmediately = true }, JsonOptions));
        }

        return id;
    }

    private static async Task<Guid> ApplyAsync(Person candidate, Guid job, object? attachments = null) =>
        (await DataAsync(await candidate.Client.PostAsJsonAsync($"{Root}/{job}/apply", new
        {
            coverLetter = "I have eight years on acute wards.",
            attachments = attachments ?? Array.Empty<object>()
        }, JsonOptions))).GetProperty("applicationId").GetGuid();

    private static async Task DecideAsync(
        Person employer, Guid application, string status, string? reason = null, bool visible = true) =>
        await DataAsync(await employer.Client.PostAsJsonAsync(
            $"{Root}/applications/{application}/decide",
            new { status, reason, reasonVisibleToCandidate = visible },
            JsonOptions));

    private static async Task<Guid> InterviewAsync(
        Person employer, Guid application, DateTimeOffset at, string? title = null, object[]? participants = null) =>
        (await DataAsync(await employer.Client.PostAsJsonAsync($"{Root}/applications/{application}/interviews", new
        {
            mode = "OnSite",
            scheduledAt = at,
            durationMinutes = 45,
            title,
            locationAddress = Address,
            instructions = $"Ring the bell, or call {Phone}.",
            participants = participants ?? []
        }, JsonOptions))).GetProperty("interviewId").GetGuid();

    private static async Task<Guid> OfferAsync(Person employer, Guid application) =>
        (await DataAsync(await employer.Client.PostAsJsonAsync($"{Root}/applications/{application}/offers", new
        {
            salaryAmount = 32000,
            currencyCode = "GBP",
            salaryPeriod = "Yearly",
            expiresAt = DateTimeOffset.UtcNow.AddDays(10),
            extendImmediately = true
        }, JsonOptions))).GetProperty("offerId").GetGuid();

    private static async Task ReportAsync(Person person, Guid job, string detail) =>
        await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/postings/{job}/reports", new { reason = "FeeRequested", detail }, JsonOptions));

    private static async Task<Guid> UploadAsync(Person person, string fileName)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        form.Add(new StringContent("image"), "kind");

        return (await DataAsync(await person.Client.PostAsync("/api/v1/media/uploads/direct", form)))
            .GetProperty("mediaId").GetGuid();
    }

    /// <summary>
    /// A saved CV and a job alert, through the domain: the module keeps both, and no route makes either yet.
    /// </summary>
    private Task SeedCvAndAlertAsync(Person member) =>
        WithContextAsync(async db =>
        {
            var owner = UserId.From(member.Id);
            var profile = await db.Set<CandidateProfile>().SingleAsync(row => row.UserId == owner);

            db.Add(Resume.Create(
                ResumeId.From(Guid.NewGuid()), profile.Id, owner, Guid.NewGuid(), "Nursing", DateTimeOffset.UtcNow,
                "Ama Mensah CV.pdf").Value);
            db.Add(JobAlert.Create(
                JobAlertId.From(Guid.NewGuid()), owner, profile.Id, "Nursing in Leeds",
                JobAlertCriteria.Create(keywords: ["nurse"]).Value, JobAlertFrequency.Daily, DateTimeOffset.UtcNow).Value);
        });

    private Task WithEmployerAsync(Guid id, Action<EmployerProfile> change) =>
        WithContextAsync(async db =>
            change(await db.Set<EmployerProfile>().SingleAsync(row => row.Id == EmployerProfileId.From(id))));

    private Task WithPostingAsync(Guid id, Action<JobPosting> change) =>
        WithContextAsync(async db =>
            change(await db.Set<JobPosting>().SingleAsync(row => row.Id == JobPostingId.From(id))));

    private async Task WithContextAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    // ── Reading back ─────────────────────────────────────────────────────────────────────────

    /// <summary>One message in a member's inbox, as its words and whether it is still waiting to be sent.</summary>
    private sealed record Notice(Guid Id, string Title, string Body, string? Route, bool IsWaiting, bool IsCalledOff);

    private Task<List<Notice>> NoticesAsync(Guid member) =>
        Factory.ReadAsync(async db => (await db.Set<Notification>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RecipientUserId == UserId.From(member))
                .OrderBy(row => row.CreatedAt)
                .ToListAsync())
            .Select(row => new Notice(
                row.Id.Value,
                row.Content.Title,
                row.Content.Body,
                row.PrimaryLink?.Route,
                row.Deliveries.Any(delivery =>
                    delivery.Channel == NotificationChannelKind.InApp
                    && delivery.Status == DeliveryStatus.Deferred
                    && delivery.DeliverAfter > DateTimeOffset.UtcNow),
                row.Deliveries.Any(delivery => delivery.ReasonCode == "CalledOff")))
            .ToList());

    /// <summary>Every row the module holds about a member as somebody looking for work.</summary>
    private Task<int> HeldAsCandidateAsync(Guid member) =>
        Factory.ReadAsync(async db =>
        {
            var id = UserId.From(member);

            return await db.Set<CandidateProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == id)
                + await db.Set<Resume>().IgnoreQueryFilters().CountAsync(row => row.UserId == id)
                + await db.Set<JobApplication>().IgnoreQueryFilters().CountAsync(row => row.ApplicantUserId == id)
                + await db.Set<SavedJob>().IgnoreQueryFilters().CountAsync(row => row.UserId == id)
                + await db.Set<JobAlert>().IgnoreQueryFilters().CountAsync(row => row.UserId == id)
                + await db.Set<Interview>().IgnoreQueryFilters().CountAsync(row =>
                    !db.Set<JobApplication>().IgnoreQueryFilters().Any(application => application.Id == row.ApplicationId))
                + await db.Set<JobOffer>().IgnoreQueryFilters().CountAsync(row =>
                    !db.Set<JobApplication>().IgnoreQueryFilters().Any(application => application.Id == row.ApplicationId));
        });

    private Task<JobPosting> PostingAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<JobPosting>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .SingleAsync(row => row.Id == JobPostingId.From(id)));

    private Task<EmployerProfile> EmployerAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<EmployerProfile>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .SingleAsync(row => row.Id == EmployerProfileId.From(id)));

    private Task<JobApplication> ApplicationAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<JobApplication>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .SingleAsync(row => row.Id == JobApplicationId.From(id)));

    private sealed record Stored(
        string Provider, string Container, Diaspora.Modules.Media.Domain.ValueObjects.StorageKey Key);

    private Task<Dictionary<Guid, Stored>> FilesAsync(params Guid[] ids)
    {
        var wanted = ids.Select(MediaId.From).ToList();

        return Factory.ReadAsync(async db => (await db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
                .Where(asset => wanted.Contains(asset.Id))
                .ToListAsync())
            .ToDictionary(
                asset => asset.Id.Value,
                asset => new Stored(asset.Location.Provider, asset.Location.Container, asset.Location.Key)));
    }

    private Task<bool> ExistAsync(Stored file) =>
        Factory.Services
            .GetRequiredService<Diaspora.Modules.Media.Extensibility.Storage.StorageProviderRegistry>()
            .Resolve(file.Provider).Value
            .ExistsAsync(file.Container, file.Key);

    private static async Task<JsonElement> GetAsync(Person person, string path) =>
        await DataAsync(await person.Client.GetAsync(path));

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        if (body.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
