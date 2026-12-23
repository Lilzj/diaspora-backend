using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Media.Application.Mapping;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Application.Uploads;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.Policies;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Collections;

/// <summary>
/// Creates a collection, or returns the existing one for that owner and kind.
/// <para>
/// Idempotent by owner and kind, because that is how a vertical actually calls it: Housing
/// asks for <em>the</em> gallery of listing 7f3c…, and a second call after a retry must not
/// produce a second gallery. The unique index enforces the same thing at the database level.
/// </para>
/// <para>
/// First whether the caller may change the thing, then whether every file named is theirs to use
/// (<see cref="MediaCollectionGate"/>), and only then is anything made: a refusal leaves everything as it was.
/// </para>
/// </summary>
public sealed class CreateCollectionCommandHandler
    : ICommandHandler<CreateCollectionCommand, MediaCollectionResponse>
{
    private readonly IMediaCollectionRepository _collections;
    private readonly MediaCollectionGate _gate;
    private readonly ICurrentUser _currentUser;
    private readonly IUnitOfWork _unitOfWork;

    public CreateCollectionCommandHandler(
        IMediaCollectionRepository collections,
        MediaCollectionGate gate,
        ICurrentUser currentUser,
        IUnitOfWork unitOfWork)
    {
        _collections = collections;
        _gate = gate;
        _currentUser = currentUser;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<MediaCollectionResponse>> Handle(
        CreateCollectionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var userId = _currentUser.UserId;

        if (userId is null)
        {
            return Result.Failure<MediaCollectionResponse>(MediaErrors.NotAuthenticated);
        }

        var kind = MediaWireNames.Parse<MediaCollectionKind>(
            request.Request.Kind,
            Error.Validation(
                MediaErrorCodes.CollectionKindMismatch, "That is not a collection kind."));

        if (kind.IsFailure)
        {
            return Result.Failure<MediaCollectionResponse>(kind.Error);
        }

        var owner = StartUploadCommandHandler.ResolveOwner(
            request.Request.OwnerType, request.Request.OwnerId);

        if (owner.IsFailure)
        {
            return Result.Failure<MediaCollectionResponse>(owner.Error);
        }

        var arranges = await _gate.RequireOwnerAsync(owner.Value, cancellationToken);

        if (arranges.IsFailure)
        {
            return Result.Failure<MediaCollectionResponse>(arranges.Error);
        }

        var mediaIds = (request.Request.MediaIds ?? []).Distinct().Select(MediaId.From).ToList();
        var capacity = MediaLimits.MaxItemsFor(kind.Value);

        // More than it could ever hold is refused by the number, before each of them is looked up.
        if (mediaIds.Count > capacity)
        {
            return Result.Failure<MediaCollectionResponse>(MediaErrors.CollectionFull(capacity));
        }

        var usable = await _gate.RequireFilesAsync(mediaIds, cancellationToken);

        if (usable.IsFailure)
        {
            return Result.Failure<MediaCollectionResponse>(usable.Error);
        }

        var collection = await _collections.GetForOwnerAsync(
            owner.Value, kind.Value, cancellationToken);

        if (collection is null)
        {
            var created = MediaCollection.Create(
                kind.Value, owner.Value, userId, request.Request.Name);

            if (created.IsFailure)
            {
                return Result.Failure<MediaCollectionResponse>(created.Error);
            }

            collection = created.Value;
            await _collections.AddAsync(collection, cancellationToken);
        }

        foreach (var mediaId in mediaIds)
        {
            var added = collection.Add(mediaId);

            if (added.IsFailure)
            {
                return Result.Failure<MediaCollectionResponse>(added.Error);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(await _gate.ShowAsync(collection, cancellationToken));
    }
}
