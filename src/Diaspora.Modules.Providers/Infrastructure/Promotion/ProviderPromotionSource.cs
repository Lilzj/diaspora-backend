using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Contracts.Providers.V1;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Providers.Infrastructure.Promotion;

/// <summary>
/// A business, as a promotion of it sees it (1 Jan 2027). Whoever may edit its page promotes it while it is open.
/// </summary>
public sealed class ProviderPromotionSource : IPromotableSubjectSource
{
    private readonly IProviderRepository _providers;

    public ProviderPromotionSource(IProviderRepository providers) => _providers = providers;

    public string SubjectType => PromotableSubjectTypes.Provider;

    public async Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default) =>
        await _providers.GetForReadAsync(ProviderId.From(subjectId), cancellationToken) is { } provider
            ? new PromotableSubject(
                provider.HasAtLeast(UserId.From(memberId), ProviderRole.Editor), StandingOf(provider))
            : null;

    private static PromotableStanding StandingOf(Provider provider) =>
        provider.Status == ProviderStatus.Archived ? PromotableStanding.Over
        : provider.IsDiscoverable ? PromotableStanding.Live
        : PromotableStanding.NotLive;
}
