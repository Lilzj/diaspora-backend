using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Guides.Domain.Versions;
using Diaspora.Modules.Guides.Observability;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Guides.Application.Services;

/// <summary>
/// Publishes the guides whose scheduled instant has passed.
/// <para>
/// A small internal service rather than logic inside the hosted publisher, so the manual
/// publish command handler can reuse the same "publish plus snapshot" sequence when it
/// arrives — one definition of what publication writes, however it is triggered.
/// </para>
/// <para>
/// Each guide is its own unit: publish, snapshot the version, save. The hosted publisher gives each of
/// them a scope of its own, and goes on when one fails. The batch is bounded, so a backlog after
/// downtime is worked through rather than swallowed whole.
/// </para>
/// </summary>
internal sealed class GuideScheduledPublicationService
{
    private readonly IGuideRepository _guides;
    private readonly IGuideVersionRepository _versions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly ILogger<GuideScheduledPublicationService> _logger;

    public GuideScheduledPublicationService(
        IGuideRepository guides,
        IGuideVersionRepository versions,
        IUnitOfWork unitOfWork,
        IGuidGenerator guids,
        IClock clock,
        ILogger<GuideScheduledPublicationService> logger)
    {
        _guides = guides;
        _versions = versions;
        _unitOfWork = unitOfWork;
        _guids = guids;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>The guides whose instant has passed, the longest overdue first.</summary>
    public Task<IReadOnlyList<GuideId>> ListDueAsync(
        int batchSize, CancellationToken cancellationToken = default) =>
        _guides.ListScheduledDueAsync(_clock.UtcNow, batchSize, cancellationToken);

    /// <summary>Publishes one of them, unless it is not due any more. Says whether it was published.</summary>
    public async Task<bool> PublishAsync(GuideId guideId, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var guide = await _guides.GetAsync(guideId, cancellationToken);

        // Published by hand, called off, moved or deleted since the list was read.
        if (guide?.ScheduledPublishAt is not { } due || due > now)
        {
            return false;
        }

        // The snapshot is taken after Publish so the version records the reading time the
        // publication computed — the same order the manual publish handler will use.
        var publishedResult = guide.Publish(now);

        if (publishedResult.IsFailure)
        {
            // Not an exception: the guide stopped being publishable since it was scheduled —
            // emptied, archived, deleted. The schedule is cancelled so the publisher does not
            // retry a guide that will refuse forever, and the author sees the draft intact.
            _logger.LogWarning(
                "Guide {GuideId} was scheduled to publish but refused: {Error}. Cancelling the schedule.",
                guide.Id.Value,
                publishedResult.Error.Code);

            guide.CancelScheduledPublication();
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return false;
        }

        var version = GuideVersion.Create(
            GuideVersionId.From(_guids.NewSequentialGuid()),
            guide.Id,
            guide.CurrentVersion,
            guide.Title,
            guide.Summary?.Summary,
            guide.Language,
            guide.CategoryKey,
            GuideSnapshotSerializer.Serialize(guide),
            revisionNotes: null,
            guide.AuthorId,
            now,
            guide.WordCount,
            guide.Reading.ReadingTimeMinutes);

        if (version.IsFailure)
        {
            _logger.LogError(
                "Snapshotting scheduled guide {GuideId} failed: {Error}.",
                guide.Id.Value,
                version.Error.Code);

            return false;
        }

        await _versions.AddAsync(version.Value, cancellationToken);

        // The outbox dispatches the guide's events with its own committed write.
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        GuideTelemetry.GuidesPublished.Add(1);
        GuideTelemetry.GuideVersionsCreated.Add(1);

        _logger.LogInformation(
            "Published scheduled guide {GuideId} as version {Version}.",
            guide.Id.Value,
            guide.CurrentVersion);

        return true;
    }
}
