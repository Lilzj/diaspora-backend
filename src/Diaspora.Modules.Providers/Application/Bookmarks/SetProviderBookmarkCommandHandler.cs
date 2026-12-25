using Diaspora.Application.Abstractions;
using Diaspora.Modules.Providers.Application.Services;
using Diaspora.Modules.Providers.Domain.Errors;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Providers.Application.Bookmarks;

/// <summary>
/// Saves or unsaves a provider, through Community.
/// <para>
/// A provider is saved by whoever may open its page — saving one that was deleted five minutes ago
/// would create a bookmark the saved-collections screen can never render. Taking one off the list
/// asks nothing about the provider: the list is the member's own, and the page may have closed since.
/// </para>
/// </summary>
public sealed class SetProviderBookmarkCommandHandler : ICommandHandler<SetProviderBookmarkCommand>
{
    private readonly IProviderRepository _providers;
    private readonly ProviderBookmarkService _bookmarks;
    private readonly ProviderAuthorizationService _authorization;

    public SetProviderBookmarkCommandHandler(
        IProviderRepository providers,
        ProviderBookmarkService bookmarks,
        ProviderAuthorizationService authorization)
    {
        _providers = providers;
        _bookmarks = bookmarks;
        _authorization = authorization;
    }

    public async Task<Result> Handle(
        SetProviderBookmarkCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure(caller.Error);
        }

        var providerId = ProviderId.From(command.ProviderId);

        if (!command.IsSaved)
        {
            return await _bookmarks.RemoveAsync(providerId, caller.Value, cancellationToken);
        }

        var provider = await _providers.GetForReadAsync(providerId, cancellationToken);

        return provider is not null && await _authorization.CanOpenAsync(provider, cancellationToken)
            ? await _bookmarks.SaveAsync(providerId, caller.Value, cancellationToken)
            : Result.Failure(ProviderErrors.NotFound);
    }
}
