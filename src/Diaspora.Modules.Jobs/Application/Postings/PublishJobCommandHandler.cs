using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Jobs.Application.Mapping;
using Diaspora.Modules.Jobs.Application.Services;
using Diaspora.Modules.Jobs.Contracts.V1.Responses;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Errors;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Jobs.Application.Postings;

/// <summary>
/// Publishes a posting.
/// <para>
/// The closing date is part of the publication rather than an edit after it, so a posting whose date is
/// already past is refused rather than published-then-expired — which would fire every matching
/// alert for a vacancy nobody can apply to.
/// </para>
/// </summary>
public sealed class PublishJobCommandHandler : ICommandHandler<PublishJobCommand, JobResponse>
{
    private readonly IJobPostingRepository _postings;
    private readonly IUnitOfWork _unitOfWork;
    private readonly JobAuthorizationService _authorization;
    private readonly IClock _clock;

    public PublishJobCommandHandler(
        IJobPostingRepository postings,
        IUnitOfWork unitOfWork,
        JobAuthorizationService authorization,
        IClock clock)
    {
        _postings = postings;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _clock = clock;
    }

    public async Task<Result<JobResponse>> Handle(
        PublishJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var posting = await _postings.GetAsync(
            JobPostingId.From(command.JobId), cancellationToken);

        if (posting is null)
        {
            return Result.Failure<JobResponse>(JobErrors.PostingNotFound);
        }

        var employer = await _authorization.RequirePostingAccessAsync(
            posting, EmployerMemberRole.Recruiter, cancellationToken);

        if (employer.IsFailure)
        {
            return Result.Failure<JobResponse>(employer.Error);
        }

        var now = _clock.UtcNow;

        var closingAt = command.Request.ClosingAt;

        if (command.Request.StartsOn is { } startsOn)
        {
            var moved = posting is { LengthAmount: { } amount, LengthUnit: { } unit }
                ? posting.SetSchedule(startsOn, amount, unit, now)
                : Result.Failure(JobErrors.ScheduleInvalid);

            if (moved.IsFailure)
            {
                return Result.Failure<JobResponse>(moved.Error);
            }

            // Moving the work moves the closing date with it, also one that is still ahead.
            closingAt ??= posting.ScheduleEndsAt;
        }

        // The date goes in with the publication and not before it. A later date by itself opens a job that ran
        // out, and what is open cannot be published.
        var published = posting.Publish(
            now, _authorization.CallerId, command.Request.OpenImmediately, closingAt);

        if (published.IsFailure)
        {
            return Result.Failure<JobResponse>(published.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(JobMapper.ToResponse(
            posting, employer.Value, now, canManage: true,
            isOnEmployerTeam: _authorization.BelongsTo(employer.Value)));
    }
}
