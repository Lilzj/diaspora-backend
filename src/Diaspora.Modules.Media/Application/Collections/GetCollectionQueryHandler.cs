using Diaspora.Application.Abstractions;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.Identifiers;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Collections;

/// <summary>
/// Reads a collection, filtered to the assets the caller may actually see.
/// <para>
/// One that has nothing to show the caller does not exist for them: its name, and what it belongs to, are for
/// whoever arranges it and for staff.
/// </para>
/// </summary>
public sealed class GetCollectionQueryHandler
    : IQueryHandler<GetCollectionQuery, MediaCollectionResponse>
{
    private readonly IMediaCollectionRepository _collections;
    private readonly MediaCollectionGate _gate;
    private readonly MediaAccessGuard _guard;

    public GetCollectionQueryHandler(
        IMediaCollectionRepository collections,
        MediaCollectionGate gate,
        MediaAccessGuard guard)
    {
        _collections = collections;
        _gate = gate;
        _guard = guard;
    }

    public async Task<Result<MediaCollectionResponse>> Handle(
        GetCollectionQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var collection = await _collections.GetAsync(
            MediaCollectionId.From(request.CollectionId), cancellationToken);

        if (collection is null)
        {
            return Result.Failure<MediaCollectionResponse>(MediaErrors.CollectionNotFound);
        }

        var shown = await _gate.ShowAsync(collection, cancellationToken);

        if (shown.Items.Count == 0 && !_guard.IsAdministrator)
        {
            var arranges = await _gate.RequireOwnerAsync(collection.Owner, cancellationToken);

            if (arranges.IsFailure)
            {
                return Result.Failure<MediaCollectionResponse>(arranges.Error);
            }
        }

        return Result.Success(shown);
    }
}
