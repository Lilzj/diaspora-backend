using Diaspora.Modules.Media.Application.Uploads;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Services;

/// <summary>
/// What a client may say that a file belongs to: something it may change, or nothing yet (23 Dec 2026).
/// <para>
/// <b>For what comes from a client, and only for that.</b> A module that attaches a file to something of its own has
/// asked its own rules already, and most modules have no answer to give here: see
/// <see cref="Assets.AttachMediaCommand.OwnerConfirmed"/>.
/// </para>
/// <para>
/// <b>There is one refusal.</b> Whether the thing is somebody else's, does not exist, or belongs to a module that has
/// not said who may change it, it is not a valid owner for the caller's file. Which of the three it is would say
/// something about what other people have.
/// </para>
/// </summary>
public sealed class MediaOwnerGate
{
    private readonly MediaAccessGuard _guard;

    public MediaOwnerGate(MediaAccessGuard guard) => _guard = guard;

    /// <summary>The owner that a request names, once the caller is known to be somebody who may name it.</summary>
    public async Task<Result<MediaOwner>> ResolveAsync(
        string? ownerType, Guid? ownerId, CancellationToken cancellationToken = default)
    {
        var owner = StartUploadCommandHandler.ResolveOwner(ownerType, ownerId);

        if (owner.IsFailure || !owner.Value.IsAssigned)
        {
            return owner;
        }

        var allowed = await _guard.CanManageOwnerAsync(owner.Value, cancellationToken);

        return allowed.IsSuccess ? owner : Result.Failure<MediaOwner>(MediaErrors.ReferenceOwnerInvalid);
    }
}
