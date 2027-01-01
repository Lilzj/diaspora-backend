using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// Whether somebody can pay to promote something now: it is theirs to promote, and people can find it (owner,
/// 1 Jan 2027).
/// <para>
/// The module that owns it answers. Asked before an order is taken, for a first purchase and for more days of one, so
/// that nobody pays for something that will not be shown.
/// </para>
/// </summary>
public sealed class PromotableSubjects
{
    private readonly Dictionary<string, IPromotableSubjectSource> _sources;

    public PromotableSubjects(IEnumerable<IPromotableSubjectSource> sources) =>
        _sources = sources.ToDictionary(source => source.SubjectType, StringComparer.Ordinal);

    /// <summary>Why a member cannot promote something, or success when they can.</summary>
    public async Task<Result> CheckAsync(
        SubjectReference subject, Guid memberId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);

        var found = subject.SubjectId != Guid.Empty
            && _sources.TryGetValue(subject.SubjectType.ToString(), out var source)
                ? await source.DescribeAsync(subject.SubjectId, memberId, cancellationToken)
                : null;

        return found switch
        {
            // One answer for both, so that nobody finds out what exists by trying to promote it.
            null or { IsTheirs: false } => Result.Failure(Error.Forbidden(
                FinancialErrorCodes.PlacementSubjectNotYours, "You can only promote something you look after.")),
            { Standing: PromotableStanding.Live } => Result.Success(),
            { Standing: PromotableStanding.Over } => Result.Failure(Error.Conflict(
                FinancialErrorCodes.PlacementSubjectOver, "This is over, so there is nothing left to promote.")),
            _ => Result.Failure(Error.Conflict(
                FinancialErrorCodes.PlacementSubjectNotLive,
                "People cannot find this at the moment, so there is nothing to promote yet."))
        };
    }
}
