using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Policies;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Jobs.Infrastructure.Promotion;

/// <summary>
/// A job advert, as a promotion of it sees it (1 Jan 2027). Whoever may post for its employer promotes it, until it is
/// filled or its closing date has passed.
/// </summary>
public sealed class JobPromotionSource : IPromotableSubjectSource
{
    private readonly IJobPostingReader _postings;
    private readonly IEmployerProfileRepository _employers;
    private readonly IClock _clock;

    public JobPromotionSource(IJobPostingReader postings, IEmployerProfileRepository employers, IClock clock)
    {
        _postings = postings;
        _employers = employers;
        _clock = clock;
    }

    public string SubjectType => PromotableSubjectTypes.Job;

    public async Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default)
    {
        if (await _postings.GetForReadAsync(JobPostingId.From(subjectId), cancellationToken) is not { } posting)
        {
            return null;
        }

        var employer = await _employers.GetForReadAsync(posting.EmployerId, cancellationToken);

        return new PromotableSubject(
            employer?.HasAtLeast(UserId.From(memberId), EmployerMemberRole.Recruiter) == true,
            StandingOf(posting, employer?.CanRecruit == true));
    }

    private PromotableStanding StandingOf(JobPosting posting, bool canRecruit) =>
        JobStatusTransitions.IsTerminal(posting.Status)
            || posting.Status == JobStatus.Expired
            || posting.HasClosingDatePassed(_clock.UtcNow)
            ? PromotableStanding.Over
            : canRecruit && posting.IsDiscoverable ? PromotableStanding.Live : PromotableStanding.NotLive;
}
