using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Jobs.V1.Events;

/// <summary>
/// A published job posting changed.
/// <para>
/// One contract for every kind of edit, distinguished by <see cref="ChangedFields"/>. To the
/// consumers that matter — a search index, a cache, an analytics rollup — the fact is identical:
/// this posting changed, re-read it. Splitting it by field would make every consumer subscribe to
/// a dozen contracts to learn one thing.
/// </para>
/// <para>
/// The field names are stable strings, so a consumer can cheaply ignore a change it does not care
/// about: a salary or closing-date edit matters to a standing alert, a tag edit does not.
/// </para>
/// </summary>
public sealed record JobUpdatedIntegrationEvent : IntegrationEvent
{
    public required Guid JobId { get; init; }

    public required Guid EmployerId { get; init; }

    public Guid? ChangedBy { get; init; }

    /// <summary>
    /// Which parts moved: <c>title</c>, <c>description</c>, <c>salary</c>, <c>location</c>,
    /// <c>workplace</c>, <c>skills</c>, <c>tags</c>, <c>category</c>, <c>closing-date</c>,
    /// <c>vacancies</c>, <c>visibility</c>, <c>moderation</c>.
    /// </summary>
    public required IReadOnlyList<string> ChangedFields { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    /// <summary>
    /// Whether anybody could find the vacancy by searching after this change. Appended on 23 Dec 2026, and
    /// null on a message from before it.
    /// </summary>
    public bool? IsListedPublicly { get; init; }

    // ── 24 Dec 2026: what a suggestion shows, so that it can follow an edit. Appended, never inserted.

    /// <summary>
    /// What the vacancy is called after this change. <b>Null says nothing about the vacancy</b>: people cannot
    /// find it, or the message is from before this field. With a title, the fields below say how the vacancy is
    /// now, and one that is empty is empty now.
    /// </summary>
    public string? Title { get; init; }

    public string? Slug { get; init; }

    public string? Summary { get; init; }

    public string? CategoryKey { get; init; }

    public string? CountryCode { get; init; }

    public string? RegionName { get; init; }

    public string? CityName { get; init; }

    /// <summary>When it closes. Null, with a title, for one that is open until its employer closes it.</summary>
    public DateTimeOffset? ClosingAt { get; init; }

    /// <summary>
    /// Whether it is still open. People can find one that is filled or has run out, and its employer can still
    /// edit it. Null without a title.
    /// </summary>
    public bool? IsOpen { get; init; }
}
