namespace Diaspora.Contracts.Financial.V1.Placements;

/// <summary>
/// What somebody pays for right now over a subject, for a module that puts the subject forward because of that
/// (24 Dec 2026).
/// <para>
/// <b>Why a seam, when a message says that a placement started or ended.</b> One subject can have several placements,
/// and their messages can arrive late, twice or in another order than they were sent. A module that keeps one mark for
/// a subject asks here whenever one arrives, so the last of them leaves what is true.
/// </para>
/// </summary>
public interface IRunningPlacementReader
{
    /// <summary>The strongest placement in force over a subject, or null when there is none.</summary>
    /// <param name="subjectType">Its type, by the name that the messages about placements give it.</param>
    /// <param name="subjectId">Its identifier in the module that owns it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<RunningPlacement?> FindStrongestAsync(
        string subjectType, Guid subjectId, CancellationToken cancellationToken = default);
}

/// <summary>A placement that is in force.</summary>
/// <param name="PriorityWeight">What ranking should weight the subject by. 1.0 is no change.</param>
/// <param name="EndsAt">When it lapses, or null when it has no end.</param>
public sealed record RunningPlacement(decimal PriorityWeight, DateTimeOffset? EndsAt);
