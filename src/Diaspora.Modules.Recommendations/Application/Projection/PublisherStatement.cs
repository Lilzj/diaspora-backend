using Diaspora.Contracts.Events;
using Diaspora.Modules.Recommendations.Domain.Candidates;

namespace Diaspora.Modules.Recommendations.Application.Projection;

/// <summary>What a publication says of the check on whoever published it.</summary>
/// <param name="PublisherId">
/// Whose check it is: see <see cref="RecommendationCandidate.PublisherId"/>. Null when a member published it without a
/// profile or an organization, and then nobody's check is about it.
/// </param>
/// <param name="IsVerified">Whether it stood then. A newer message may have been heard since.</param>
/// <param name="SaidAt">
/// When the publication was written: <see cref="IIntegrationEvent.OccurredAt"/>. The check was read a little earlier.
/// </param>
public sealed record PublisherStatement(Guid? PublisherId, bool IsVerified, DateTimeOffset SaidAt);
