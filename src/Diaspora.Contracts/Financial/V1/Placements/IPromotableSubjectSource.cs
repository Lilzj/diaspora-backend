namespace Diaspora.Contracts.Financial.V1.Placements;

/// <summary>
/// One kind of thing that somebody can pay to promote, answered for by the module that owns it (1 Jan 2027).
/// <para>
/// <b>Why a seam.</b> The module that sells a promotion knows a type and an identifier and may not look at what they
/// name. Who looks after a thing, and whether people can find it, is known where it lives, and is asked for there
/// before a payment is opened. A kind that nobody answers for cannot be promoted.
/// </para>
/// </summary>
public interface IPromotableSubjectSource
{
    /// <summary>Which kind: one of <see cref="PromotableSubjectTypes"/>.</summary>
    string SubjectType { get; }

    /// <summary>What a promotion of one thing would be worth to one member now, or null when there is no such thing.</summary>
    /// <param name="subjectId">Its identifier in the module that owns it.</param>
    /// <param name="memberId">
    /// Who the promotion is for. Passed rather than read from the request, because staff can act for somebody.
    /// </param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default);
}

/// <summary>Something that can be promoted, as one member stands to it.</summary>
/// <param name="IsTheirs">
/// Whether they look after it: they put it up, or they may change what it says for the business, the employer or the
/// organisation behind it.
/// </param>
/// <param name="Standing">Whether people can find it.</param>
public sealed record PromotableSubject(bool IsTheirs, PromotableStanding Standing);

/// <summary>Whether people can find something.</summary>
public enum PromotableStanding
{
    /// <summary>They can.</summary>
    Live = 1,

    /// <summary>They cannot for now: it is a draft, closed for a while, or out of sight.</summary>
    NotLive = 2,

    /// <summary>It is over: sold, let, filled, held, called off or taken away.</summary>
    Over = 3
}

/// <summary>The kinds of things that can be promoted, by the names that the messages about promotions give them.</summary>
public static class PromotableSubjectTypes
{
    public const string MarketplaceListing = "MarketplaceListing";
    public const string HousingListing = "HousingListing";
    public const string Job = "Job";
    public const string Provider = "Provider";
    public const string Organization = "Organization";
    public const string Event = "Event";
    public const string Guide = "Guide";
}
