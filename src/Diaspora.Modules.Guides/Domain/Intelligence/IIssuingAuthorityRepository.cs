using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Identifiers;

namespace Diaspora.Modules.Guides.Domain.Intelligence;

/// <summary>
/// How the application layer reaches the register of issuing authorities.
/// <para>
/// <b><see cref="FindByVerificationCaseAsync"/> is for messages from before 24 Dec 2026.</b> A decision from
/// Trust names its subject since then, so the authority is read by its own identifier, archived or not.
/// </para>
/// </summary>
public interface IIssuingAuthorityRepository
{
    Task<IssuingAuthority?> GetAsync(
        IssuingAuthorityId id, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IOfficialNoticeRepository.GetIncludingArchivedAsync" />
    Task<IssuingAuthority?> GetIncludingArchivedAsync(
        IssuingAuthorityId id, CancellationToken cancellationToken = default);

    /// <summary>Every authority issuing for one country, ordered by name.</summary>
    Task<IReadOnlyList<IssuingAuthority>> ListForCountryAsync(
        string countryCode,
        AuthorityType? type = null,
        bool verifiedOnly = false,
        CancellationToken cancellationToken = default);

    /// <summary>Several authorities by identifier, in one round trip. The N+1 guard.</summary>
    Task<IReadOnlyDictionary<IssuingAuthorityId, IssuingAuthority>> GetByIdsAsync(
        IReadOnlyCollection<IssuingAuthorityId> ids, CancellationToken cancellationToken = default);

    /// <summary>The authority whose last submission opened this case.</summary>
    Task<IssuingAuthority?> FindByVerificationCaseAsync(
        Guid verificationCaseId, CancellationToken cancellationToken = default);

    Task AddAsync(IssuingAuthority authority, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IOfficialNoticeRepository.Remove" />
    void Remove(IssuingAuthority authority);
}
