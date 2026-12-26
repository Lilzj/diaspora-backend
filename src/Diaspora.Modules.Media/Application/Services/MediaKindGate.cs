using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Services;

/// <summary>
/// Whether the caller may upload this kind of file (25 Dec 2026).
/// <para>
/// A route is authorised before anybody has read which kind the file is, so the upload routes ask for the broadest
/// permission, the one for a photograph. This asks for the kind's own, and its refusal says what the account needs.
/// </para>
/// <para>
/// <b>Not for an appeal.</b> <see cref="Uploads.UploadForAppealCommand"/> has a permission of its own, which a suspended
/// member keeps, and the kind is not the caller's to choose there.
/// </para>
/// </summary>
public sealed class MediaKindGate
{
    private readonly IPermissionService _permissions;

    public MediaKindGate(IPermissionService permissions) => _permissions = permissions;

    /// <summary>
    /// The policy that a kind asks for. A kind without one may be uploaded by nobody, so a new kind stays closed until
    /// somebody has decided who may send it.
    /// </summary>
    public static string? PolicyFor(MediaKind kind) => kind switch
    {
        MediaKind.Image => MediaPolicies.UploadImage,
        MediaKind.Video => MediaPolicies.UploadVideo,
        MediaKind.Audio => MediaPolicies.UploadAudio,

        // An archive is paperwork in one file, and evidence is sent by people who are not verified yet.
        MediaKind.Document or MediaKind.Archive or MediaKind.VerificationDocument => MediaPolicies.UploadDocument,

        _ => null
    };

    public async Task<Result> ConfirmAsync(MediaKind kind, CancellationToken cancellationToken = default)
    {
        if (PolicyFor(kind) is not { } policy)
        {
            return Result.Failure(MediaErrors.KindNotAccepted);
        }

        return await _permissions.AuthorizeAsync(policy, cancellationToken)
            ? Result.Success()
            : Result.Failure(MediaErrors.KindNotPermitted(kind));
    }
}
