using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Media.Infrastructure.Platform;

/// <summary>
/// What a module that may not use this one says about who may open its files, as a policy like any other (23 Dec 2026).
/// See <see cref="IFileAudience"/>.
/// <para>
/// It lets somebody read a file or says nothing, and never refuses: whoever uploaded a file keeps seeing it. Nobody
/// arranges a collection through it, because the platform's question is only about seeing.
/// </para>
/// </summary>
public sealed class FileAudiencePolicy : IMediaAccessPolicy
{
    private readonly IFileAudience _audience;

    public FileAudiencePolicy(IFileAudience audience)
    {
        ArgumentNullException.ThrowIfNull(audience);

        _audience = audience;
    }

    public MediaOwnerType OwnerType => _audience.OwnerType;

    public async Task<MediaAccessDecision> EvaluateAsync(
        MediaAccessRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return request is { RequestedLevel: MediaAccessLevel.Read, Role: { } role }
            && await _audience.IncludesCallerAsync(request.OwnerId, role, cancellationToken)
            ? MediaAccessDecision.Allow("The page this file is on is open to the caller.")
            : MediaAccessDecision.Abstain();
    }
}
