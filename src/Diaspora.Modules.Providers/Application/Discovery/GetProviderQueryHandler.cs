using Diaspora.Application.Abstractions;
using Diaspora.Modules.Providers.Application.Mapping;
using Diaspora.Modules.Providers.Application.Services;
using Diaspora.Modules.Providers.Contracts.V1.Responses;
using Diaspora.Modules.Providers.Domain.Errors;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Providers.Application.Discovery;

/// <summary>
/// Reads one provider.
/// <para>
/// <b>A provider the caller may not see returns "not found", not "forbidden".</b> The difference
/// matters: a 403 confirms that a provider with that slug exists, which is exactly what somebody
/// probing an unlisted profile wants to learn. A 404 tells them nothing.
/// </para>
/// </summary>
public sealed class GetProviderQueryHandler : IQueryHandler<GetProviderQuery, ProviderResponse>
{
    private readonly IProviderRepository _providers;
    private readonly ProviderAuthorizationService _authorization;
    private readonly ProviderReadContextBuilder _contexts;
    private readonly ProviderMapper _mapper;

    public GetProviderQueryHandler(
        IProviderRepository providers,
        ProviderAuthorizationService authorization,
        ProviderReadContextBuilder contexts,
        ProviderMapper mapper)
    {
        _providers = providers;
        _authorization = authorization;
        _contexts = contexts;
        _mapper = mapper;
    }

    public async Task<Result<ProviderResponse>> Handle(
        GetProviderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var provider = await LoadAsync(query, cancellationToken);

        if (provider is null || !await _authorization.CanOpenAsync(provider, cancellationToken))
        {
            return Result.Failure<ProviderResponse>(ProviderErrors.NotFound);
        }

        var context = await _contexts.BuildAsync(
            [provider],
            languageCode: query.LanguageCode,
            includeViewerReviews: true,
            cancellationToken: cancellationToken);

        return Result.Success(_mapper.ToResponse(provider, context));
    }

    private async Task<Provider?> LoadAsync(GetProviderQuery query, CancellationToken cancellationToken)
    {
        if (query.ProviderId is { } providerId)
        {
            return await _providers.GetForReadAsync(ProviderId.From(providerId), cancellationToken);
        }

        var slug = ProviderSlug.Create(query.Slug);

        return slug.IsFailure
            ? null
            : await _providers.GetBySlugAsync(slug.Value, cancellationToken);
    }
}
