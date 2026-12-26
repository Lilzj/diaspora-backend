using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>What somebody pays for right now over a subject, as other modules may read it.</summary>
public sealed class RunningPlacementReader : IRunningPlacementReader
{
    private readonly IPlacementFacts _placements;
    private readonly IClock _clock;

    public RunningPlacementReader(IPlacementFacts placements, IClock clock)
    {
        _placements = placements;
        _clock = clock;
    }

    public async Task<RunningPlacement?> FindStrongestAsync(
        string subjectType, Guid subjectId, CancellationToken cancellationToken = default)
    {
        if (!Enum.TryParse<MonetizationSubjectType>(subjectType, ignoreCase: true, out var type))
        {
            return null;
        }

        var running = await _placements.ListActiveForSubjectAsync(
            SubjectReference.Create(type, subjectId), _clock.UtcNow, cancellationToken);
        var strongest = running.MaxBy(placement =>
            (placement.PriorityWeight, placement.Window.EndsAt ?? DateTimeOffset.MaxValue));

        return strongest is null ? null : new RunningPlacement(strongest.PriorityWeight, strongest.Window.EndsAt);
    }
}
