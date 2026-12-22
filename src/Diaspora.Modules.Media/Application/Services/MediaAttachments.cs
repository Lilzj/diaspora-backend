using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Application.Assets;
using Diaspora.Modules.Media.Contracts.V1.Requests;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Integration;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using MediatR;

namespace Diaspora.Modules.Media.Application.Services;

/// <summary>
/// Constructs B5's own command envelopes on B5's side of the seam.
/// <para>
/// Deliberately thin, and that is the whole point: the work was always B5's, and the only thing
/// that moves here is which assembly writes <c>new AttachMediaCommand</c>. Dispatching through
/// <see cref="ISender"/> rather than calling the handler keeps every pipeline behaviour —
/// authorisation, validation, auditing, the transaction — exactly where it was.
/// </para>
/// <para>
/// <b>The two erase operations are the exception (21 Dec 2026)</b>, and hand straight to
/// <see cref="MediaEraser"/>: an erasure has no caller to authorise and must not save on its own. See
/// <see cref="IMediaAttachments.EraseAsync"/>.
/// </para>
/// </summary>
public sealed class MediaAttachments : IMediaAttachments
{
    private readonly ISender _sender;
    private readonly MediaEraser _eraser;

    public MediaAttachments(ISender sender, MediaEraser eraser)
    {
        _sender = sender;
        _eraser = eraser;
    }

    public Task<Result<MediaAssetResponse>> AttachAsync(
        AttachMediaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return _sender.Send(new AttachMediaCommand { Request = request }, cancellationToken);
    }

    public Task<Result<ProfileImageResponse>> PublishProfileImageAsync(
        Guid mediaId, string role, CancellationToken cancellationToken = default) =>
        _sender.Send(
            new PublishProfileImageCommand { MediaId = mediaId, Role = role }, cancellationToken);

    public Task<Result> WithdrawProfileImageAsync(
        Guid mediaId, string role, CancellationToken cancellationToken = default) =>
        _sender.Send(
            new WithdrawProfileImageCommand { MediaId = mediaId, Role = role }, cancellationToken);

    public Task<int> EraseAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        return _eraser.EraseAsync(
            [.. mediaIds.Where(id => id != Guid.Empty).Distinct().Select(MediaId.From)],
            cancellationToken);
    }

    public Task<int> EraseUploadedByAsync(
        Guid uploaderId, IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        return _eraser.EraseUploadedByAsync(
            UserId.From(uploaderId),
            [.. mediaIds.Where(id => id != Guid.Empty).Distinct().Select(MediaId.From)],
            cancellationToken);
    }

    public Task<int> EraseForOwnerAsync(
        MediaOwnerType ownerType, Guid ownerId, CancellationToken cancellationToken = default)
    {
        if (ownerType == MediaOwnerType.Unassigned)
        {
            throw new ArgumentException(
                "Unclaimed uploads belong to nobody yet; erase them by identifier.", nameof(ownerType));
        }

        var owner = MediaOwner.TryCreate(ownerType, ownerId);

        if (owner.IsFailure)
        {
            throw new ArgumentException(owner.Error.Description, nameof(ownerId));
        }

        return _eraser.EraseForOwnerAsync(owner.Value, cancellationToken);
    }
}
