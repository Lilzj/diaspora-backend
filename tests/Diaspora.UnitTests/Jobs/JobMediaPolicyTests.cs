using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Jobs.Application.Services;
using Diaspora.Modules.Jobs.Domain.Applications;
using Diaspora.Modules.Jobs.Domain.Candidates;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Jobs.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Jobs.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Jobs;

/// <summary>
/// The pictures of a job and of an employer (23 Dec 2026). An employer's page, and what somebody sends with an
/// application, are asked for over HTTP in <c>PagePicturesTests</c>. A job has no way yet to be given a picture there.
/// </summary>
public sealed class JobMediaPolicyTests
{
    private readonly Guid _file = Guid.NewGuid();
    private readonly UserId _reader = UserId.New();
    private readonly HashSet<Guid> _appliedTo = [];

    [Fact]
    public async Task The_picture_of_a_job_opens_and_closes_with_it()
    {
        var posting = JobFixtures.Posting();
        posting.AttachMedia(_file, JobMediaRole.WorkplacePhoto).IsSuccess.Should().BeTrue();

        (await OpensAsync(posting, _file)).Should().BeFalse("it is a draft");

        posting.Publish(JobFixtures.Now).IsSuccess.Should().BeTrue();
        (await OpensAsync(posting, _file)).Should().BeTrue();
        (await OpensAsync(posting, Guid.NewGuid())).Should().BeFalse("the job does not show that one");

        posting.Hide("Reported.", moderatorId: null, JobFixtures.Now);
        (await OpensAsync(posting, _file)).Should().BeFalse("staff took it down");
    }

    /// <summary>The page stays open to them from their own list of applications, so its pictures do as well.</summary>
    [Fact]
    public async Task Somebody_who_applied_still_sees_it_when_the_job_has_been_put_away()
    {
        var posting = JobFixtures.Posting();
        posting.AttachMedia(_file, JobMediaRole.WorkplacePhoto).IsSuccess.Should().BeTrue();
        posting.Publish(JobFixtures.Now).IsSuccess.Should().BeTrue();
        posting.MoveTo(JobStatus.Archived, JobFixtures.Now, changedBy: null, reason: null).IsSuccess.Should().BeTrue();

        (await OpensAsync(posting, _file)).Should().BeFalse();

        _appliedTo.Add(posting.Id.Value);
        (await OpensAsync(posting, _file)).Should().BeTrue();
    }

    [Fact]
    public async Task The_logo_and_the_cover_of_an_employer_open_with_its_page()
    {
        var cover = Guid.NewGuid();
        var employer = JobFixtures.Employer();
        employer.UpdateProfile(
            employer.Identity,
            employer.Contact,
            EmployerBranding.Create(_file, cover, tagline: null).Value,
            description: null,
            employer.PrimaryCountryCode,
            baseRevision: null).IsSuccess.Should().BeTrue();

        (await OpensAsync(employer, _file)).Should().BeTrue();
        (await OpensAsync(employer, cover)).Should().BeTrue();
        (await OpensAsync(employer, Guid.NewGuid())).Should().BeFalse("the page does not show that one");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private Task<bool> OpensAsync(JobPosting posting, Guid file) =>
        OpensAsync(posting.Id.Value, file, posting, employer: null);

    private Task<bool> OpensAsync(EmployerProfile employer, Guid file) =>
        OpensAsync(employer.Id.Value, file, posting: null, employer);

    private async Task<bool> OpensAsync(Guid page, Guid file, JobPosting? posting, EmployerProfile? employer)
    {
        var reader = Substitute.For<ICurrentUser>();
        reader.UserId.Returns(_reader);

        var postings = Substitute.For<IJobPostingReader>();
        postings.GetForReadAsync(Arg.Any<JobPostingId>(), Arg.Any<CancellationToken>()).Returns(posting);

        var employers = Substitute.For<IEmployerProfileRepository>();
        employers.GetForReadAsync(Arg.Any<EmployerProfileId>(), Arg.Any<CancellationToken>()).Returns(employer);
        employers.FindHiddenByLeavingAsync(
                Arg.Any<IReadOnlyCollection<EmployerProfileId>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<EmployerProfileId>());

        var applications = Substitute.For<IJobApplicationFacts>();
        applications.FindAppliedPostingIdsAsync(
                _reader, Arg.Any<IReadOnlyCollection<JobPostingId>>(), Arg.Any<CancellationToken>())
            .Returns(_appliedTo);

        var policy = new JobMediaPolicy(
            employers,
            postings,
            new JobAuthorizationService(
                reader, employers, Substitute.For<ICandidateProfileRepository>(), applications));

        return (await policy.EvaluateAsync(new MediaAccessRequest
        {
            Caller = _reader,
            MediaId = MediaId.From(file),
            OwnerType = policy.OwnerType,
            OwnerId = page,
            Role = MediaReferenceRoles.Attachment,
            RequestedLevel = MediaAccessLevel.Read,
            UploadedBy = UserId.New()
        })).Allowed is true;
    }
}
