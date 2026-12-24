using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Collections;

/// <summary>Applies one arrangement change to a collection that the caller arranges.</summary>
public sealed class ModifyCollectionCommandHandler
    : ICommandHandler<ModifyCollectionCommand, MediaCollectionResponse>
{
    private readonly MediaCollectionGate _gate;
    private readonly ICurrentUser _currentUser;
    private readonly IUnitOfWork _unitOfWork;

    public ModifyCollectionCommandHandler(
        MediaCollectionGate gate,
        ICurrentUser currentUser,
        IUnitOfWork unitOfWork)
    {
        _gate = gate;
        _currentUser = currentUser;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<MediaCollectionResponse>> Handle(
        ModifyCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_currentUser.UserId is null)
        {
            return Result.Failure<MediaCollectionResponse>(MediaErrors.NotAuthenticated);
        }

        // Whoever may change what the files belong to, and not whoever happened to make the collection. A staff
        // permission is not a reason to rearrange a member's gallery.
        var loaded = await _gate.LoadForChangeAsync(request.CollectionId, cancellationToken);

        if (loaded.IsFailure)
        {
            return Result.Failure<MediaCollectionResponse>(loaded.Error);
        }

        var collection = loaded.Value;
        var applied = await ApplyAsync(collection, request, cancellationToken);

        if (applied.IsFailure)
        {
            return Result.Failure<MediaCollectionResponse>(applied.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(await _gate.ShowAsync(collection, cancellationToken));
    }

    private async Task<Result> ApplyAsync(
        MediaCollection collection,
        ModifyCollectionCommand request,
        CancellationToken cancellationToken)
    {
        switch (request.Operation.Trim().ToLowerInvariant())
        {
            case "add":
                if (request.MediaId is not { } toAdd)
                {
                    return Result.Failure(MediaErrors.CollectionItemNotFound);
                }

                // Only an asset the caller may manage can be placed in a collection. Without
                // this, any member could build a gallery out of someone else's photographs.
                var usable = await _gate.RequireFilesAsync([MediaId.From(toAdd)], cancellationToken);

                if (usable.IsFailure)
                {
                    return usable;
                }

                var added = collection.Add(MediaId.From(toAdd), request.Caption);
                return added.IsFailure ? Result.Failure(added.Error) : Result.Success();

            case "remove":
                return request.MediaId is { } toRemove
                    ? collection.Remove(MediaId.From(toRemove))
                    : Result.Failure(MediaErrors.CollectionItemNotFound);

            case "reorder":
                return await _gate.ReorderAsync(
                    collection, request.MediaIds.Select(MediaId.From).ToList(), cancellationToken);

            case "promote":
                return request.MediaId is { } toPromote
                    ? collection.MakePrimary(MediaId.From(toPromote))
                    : Result.Failure(MediaErrors.CollectionItemNotFound);

            default:
                return Result.Failure(Error.Validation(
                    MediaErrorCodes.CollectionKindMismatch,
                    "That is not a collection operation."));
        }
    }
}
