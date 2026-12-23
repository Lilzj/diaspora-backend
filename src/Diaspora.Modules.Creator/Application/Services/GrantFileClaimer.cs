using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Creator.Domain.Grants;
using Diaspora.Modules.Media.Integration;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Creator.Application.Services;

/// <summary>
/// Tells Media that a grant application holds the files attached to it (23 Dec 2026).
/// <para>
/// <b>Media deletes an upload nothing has claimed after two days</b>, and a reviewer can take longer than that. Nothing
/// claimed these, so an application outlived its own documents.
/// </para>
/// <para>
/// Text that names no upload is left as it is: there is no file to keep.
/// </para>
/// </summary>
public sealed class GrantFileClaimer
{
    private readonly IMediaAttachments _media;

    public GrantFileClaimer(IMediaAttachments media) => _media = media;

    /// <summary>
    /// Claims what the application names now, and lets go of what was taken off it. Before the application is saved, and
    /// in the same save.
    /// </summary>
    /// <returns>The refusal, when one of the files is not the applicant's own upload. Do not save it then.</returns>
    public async Task<Result> ClaimAsync(GrantApplication application, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(application);

        var files = application.Attachments
            .Select(attachment => MediaFileReference.Read(attachment.Reference))
            .OfType<Guid>()
            .ToDictionary(mediaId => mediaId, _ => MediaReferenceRoles.Attachment);

        var claimed = await _media.ClaimWithRowAsync(
            application.ApplicantUserId,
            MediaOwnerType.GrantApplication,
            application.Id.Value,
            files,
            cancellationToken);

        if (claimed.IsSuccess)
        {
            await _media.ReleaseWithRowAsync(
                MediaOwnerType.GrantApplication, application.Id.Value, files.Keys, cancellationToken);
        }

        return claimed;
    }

    /// <summary>
    /// Erases every file an application holds: the stored files first, their rows with the caller's save. See
    /// <c>IMediaAttachments.EraseForOwnerAsync</c>.
    /// </summary>
    public Task EraseAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        _media.EraseForOwnerAsync(MediaOwnerType.GrantApplication, applicationId, cancellationToken);
}
