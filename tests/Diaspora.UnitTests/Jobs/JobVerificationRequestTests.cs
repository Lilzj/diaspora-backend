using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Modules.Jobs.Infrastructure.Trust;
using Diaspora.Modules.Trust.Extensibility;
using Diaspora.Modules.Trust.Extensibility.Handlers;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Jobs.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Jobs;

/// <summary>
/// What Jobs sends when it asks Trust to check an employer or a posting — 22 Dec 2026. No route reaches either ask
/// yet, so nothing else would notice that Trust refuses what is sent.
/// </summary>
public sealed class JobVerificationRequestTests
{
    private static readonly Guid[] Files = [Guid.NewGuid(), Guid.NewGuid()];

    [Fact]
    public async Task An_employer_is_asked_about_as_a_business_check_accepts()
    {
        var employer = JobFixtures.Employer();

        var sent = await SentAsync(jobs => jobs.SubmitEmployerAsync(employer, employer.OwnerUserId, Files, notes: null));

        sent.Subject.Should().Be(
            TrustVerificationSubject.For(TrustVerificationSubjectTypes.Business, employer.Id.Value));
        ShouldSuit(new BusinessVerificationHandler(), sent);
    }

    [Fact]
    public async Task A_posting_is_asked_about_as_an_organization_check_accepts()
    {
        var posting = JobFixtures.Posting();

        var sent = await SentAsync(jobs => jobs.SubmitPostingAsync(posting, JobFixtures.NewUserId(), Files, notes: null));

        sent.Subject.Should().Be(
            TrustVerificationSubject.For(TrustVerificationSubjectTypes.Organization, posting.Id.Value));
        ShouldSuit(new OrganizationVerificationHandler(), sent);
    }

    /// <summary>Held against Trust's own rule for that kind of check, and not against a copy of it.</summary>
    private static void ShouldSuit(IVerificationTypeHandler rule, TrustVerificationSubmissionRequest sent)
    {
        sent.VerificationType.Should().Be(rule.Type.ToString());
        sent.Evidence.Select(document => document.MediaId).Should().Equal(Files);
        sent.Evidence.Select(document => document.DocumentType).Should()
            .BeSubsetOf(rule.AcceptedDocuments.Select(accepted => accepted.ToString()));
        sent.CorrelationId.Should().BeNull("Trust answers one with the case it already decided");
    }

    private static async Task<TrustVerificationSubmissionRequest> SentAsync(
        Func<JobTrustVerificationProvider, Task<Result<Guid>>> ask)
    {
        TrustVerificationSubmissionRequest? sent = null;
        var opened = new TrustVerificationSubmissionResult
        {
            VerificationId = Guid.NewGuid(),
            Status = "Pending",
            IsDuplicate = false,
            SubmittedAt = JobFixtures.Now
        };

        var trust = Substitute.For<ITrustVerificationSubmission>();
        trust.SubmitAsync(
                Arg.Do<TrustVerificationSubmissionRequest>(request => sent = request), Arg.Any<CancellationToken>())
            .Returns(Result.Success(opened));

        var asked = await ask(
            new JobTrustVerificationProvider(NullLogger<JobTrustVerificationProvider>.Instance, trust));

        asked.Value.Should().Be(opened.VerificationId);

        return sent!;
    }
}
