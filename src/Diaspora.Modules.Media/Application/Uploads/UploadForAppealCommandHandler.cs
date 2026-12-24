using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Media.Application.Mapping;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.Policies;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Uploads;

/// <summary>Stores a file for an appeal, and sets it aside for one.</summary>
public sealed class UploadForAppealCommandHandler
    : ICommandHandler<UploadForAppealCommand, MediaAssetResponse>
{
    private readonly UploadCoordinator _uploads;
    private readonly IMediaAssetsForAppeal _assets;
    private readonly MediaMapper _mapper;
    private readonly ICurrentUser _currentUser;
    private readonly IUnitOfWork _unitOfWork;

    public UploadForAppealCommandHandler(
        UploadCoordinator uploads,
        IMediaAssetsForAppeal assets,
        MediaMapper mapper,
        ICurrentUser currentUser,
        IUnitOfWork unitOfWork)
    {
        _uploads = uploads;
        _assets = assets;
        _mapper = mapper;
        _currentUser = currentUser;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<MediaAssetResponse>> Handle(
        UploadForAppealCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var userId = _currentUser.UserId;

        if (userId is null)
        {
            return Result.Failure<MediaAssetResponse>(MediaErrors.NotAuthenticated);
        }

        var contentType = MediaContentType.TryCreate(request.ContentType);

        if (contentType.IsFailure)
        {
            return Result.Failure<MediaAssetResponse>(contentType.Error);
        }

        if (await _assets.CountWaitingAsync(userId, cancellationToken) >= MediaLimits.MaxWaitingForAppeal)
        {
            return Result.Failure<MediaAssetResponse>(MediaErrors.TooManyWaitingForAppeal);
        }

        var asset = await _uploads.UploadDirectAsync(
            userId,
            MediaKind.VerificationDocument,
            contentType.Value,
            SafeFileName.Create(request.FileName),
            request.Content,
            MediaOwner.Unassigned,
            role: null,
            cancellationToken);

        if (asset.IsFailure)
        {
            return Result.Failure<MediaAssetResponse>(asset.Error);
        }

        asset.Value.KeepForAppeal();

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(_mapper.ToResponse(asset.Value));
    }
}
