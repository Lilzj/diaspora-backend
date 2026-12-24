namespace Diaspora.Modules.Jobs.Contracts.V1.Requests;

/// <summary>
/// Publishes a posting, or puts back one that ran out, was closed or was archived. It is the same posting:
/// everybody who applied is still there.
/// <para>
/// <see cref="OpenImmediately"/> defaults to true, which is the ordinary case. Publishing without
/// opening is the employer who wants the role visible before the application window starts — a
/// real thing employers do, and one most job products cannot express.
/// </para>
/// </summary>
public sealed record PublishJobRequest
{
    public bool OpenImmediately { get; init; } = true;

    /// <summary>
    /// When applications stop. Must be in the future. When omitted, a date that is still ahead is kept. Without
    /// one a simple job closes when its work is over, and any other is open until it is closed.
    /// </summary>
    public DateTimeOffset? ClosingAt { get; init; }

    /// <summary>
    /// Another day for the work of a simple job, which is what one needs whose day has passed. It lasts as long as
    /// it did.
    /// </summary>
    public DateOnly? StartsOn { get; init; }
}
