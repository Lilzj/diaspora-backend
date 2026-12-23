using Diaspora.Application.Abstractions;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Events;
using Diaspora.Modules.Jobs.Domain.Postings;
using MediatR;

namespace Diaspora.Modules.Jobs.Application.EventHandlers;

/// <summary>
/// Tells the other modules when people can no longer find a vacancy, and when they can again.
/// <para>
/// Recommendations suggests vacancies from a copy of its own. It heard of one that was published, closed or
/// archived. It did not hear of one that staff hid, nor of a closed one that its employer opened again.
/// </para>
/// <para>
/// <b>Closing is said as an edit, and opening as a publication that is not the first.</b> Not as the end of the
/// vacancy, which ends a paid placement too. Only a publication carries all that a card shows, and the posting
/// is read back for it, so what is said is what is true after the change.
/// </para>
/// </summary>
public sealed class JobPostingDiscoverabilityEventHandler :
    INotificationHandler<DomainEventNotification<JobPostingModerationChangedDomainEvent>>,
    INotificationHandler<DomainEventNotification<JobPostingUpdatedDomainEvent>>,
    INotificationHandler<DomainEventNotification<JobPostingStatusChangedDomainEvent>>
{
    private readonly JobIntegrationEventRelay _relay;
    private readonly IJobPostingRepository _postings;

    public JobPostingDiscoverabilityEventHandler(JobIntegrationEventRelay relay, IJobPostingRepository postings)
    {
        _relay = relay;
        _postings = postings;
    }

    public async Task Handle(
        DomainEventNotification<JobPostingModerationChangedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var decided = notification.DomainEvent;
        var posting = await _postings.GetAsync(decided.PostingId, cancellationToken);

        if (posting is null)
        {
            return;
        }

        if (decided.CurrentState == JobModerationState.Hidden)
        {
            // Who decided is not said.
            await _relay.PublishAsync(
                new JobPostingUpdatedDomainEvent
                {
                    PostingId = posting.Id,
                    EmployerId = posting.EmployerId,
                    ChangedFields = ["moderation"]
                },
                cancellationToken);
        }
        else if (decided.PreviousState == JobModerationState.Hidden)
        {
            await OpenAsync(posting, cancellationToken);
        }
    }

    /// <summary>Only what opens it. An edit that closes it says so itself.</summary>
    public async Task Handle(
        DomainEventNotification<JobPostingUpdatedDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var edited = notification.DomainEvent;

        if (edited.ChangedFields.Contains("visibility"))
        {
            await OpenAsync(await _postings.GetAsync(edited.PostingId, cancellationToken), cancellationToken);
        }
    }

    /// <summary>
    /// Only a closed vacancy that is open again, which is what a later closing date does to it. One that is
    /// published again says so itself as well, and hearing it twice changes nothing.
    /// </summary>
    public async Task Handle(
        DomainEventNotification<JobPostingStatusChangedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var moved = notification.DomainEvent;

        if (moved is { PreviousStatus: JobStatus.Expired, CurrentStatus: JobStatus.Open })
        {
            await OpenAsync(await _postings.GetAsync(moved.PostingId, cancellationToken), cancellationToken);
        }
    }

    /// <summary>
    /// If people can find it now, and it is still open. It keeps the date it was published, because newer things
    /// are suggested first.
    /// </summary>
    private async Task OpenAsync(JobPosting? posting, CancellationToken cancellationToken)
    {
        if (posting is not
            {
                IsDiscoverable: true,
                Status: not (JobStatus.Filled or JobStatus.Expired),
                PublishedAt: { } publishedAt
            })
        {
            return;
        }

        await _relay.PublishAsync(
            new JobPostingPublishedDomainEvent
            {
                PostingId = posting.Id,
                EmployerId = posting.EmployerId,
                Title = posting.Title.Value,
                Slug = posting.Slug.Value,
                CategoryKey = posting.CategoryKey,
                CountryCode = posting.Location.CountryCode,
                IsFirstPublication = false,
                PublishedAt = publishedAt
            },
            cancellationToken);
    }
}
