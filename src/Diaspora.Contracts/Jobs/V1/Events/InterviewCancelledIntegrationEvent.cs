using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Jobs.V1.Events;

/// <summary>
/// An interview was called off (22 Dec 2026).
/// <para>
/// <b>Until this, nobody was told.</b> The domain event had been raised since the module shipped and nothing
/// carried it further, so a candidate could travel to an appointment that was not happening.
/// </para>
/// <para>
/// <see cref="CancelledByCandidate"/> says whose decision it was, because that decides who still has to hear
/// it: the other side. Who at the employer it was is not said, and neither side needs it.
/// </para>
/// </summary>
public sealed record InterviewCancelledIntegrationEvent : IntegrationEvent
{
    public required Guid InterviewId { get; init; }

    public required Guid ApplicationId { get; init; }

    public required Guid JobId { get; init; }

    public required Guid EmployerId { get; init; }

    public required Guid CandidateId { get; init; }

    /// <summary>What the job is called, so that a message can say which interview it was.</summary>
    public string? JobTitle { get; init; }

    /// <summary>When it was going to be.</summary>
    public required DateTimeOffset ScheduledAt { get; init; }

    /// <summary>
    /// True when the candidate called it off, which includes leaving the platform. False when the employer
    /// did, or closed.
    /// </summary>
    public required bool CancelledByCandidate { get; init; }

    /// <summary>The reason given to the candidate, in the words of whoever cancelled. Always optional.</summary>
    public string? Reason { get; init; }

    public required DateTimeOffset CancelledAt { get; init; }

    /// <summary>The candidate's member identity. Null when the application could not be read.</summary>
    public Guid? CandidateUserId { get; init; }

    /// <summary>The employer's notifiable member: its current primary owner. Null when it could not be read.</summary>
    public Guid? EmployerUserId { get; init; }
}
