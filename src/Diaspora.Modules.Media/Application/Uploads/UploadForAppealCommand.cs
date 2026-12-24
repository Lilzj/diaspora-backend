using Diaspora.Application.Abstractions;
using Diaspora.Modules.Media.Contracts.V1.Responses;

namespace Diaspora.Modules.Media.Application.Uploads;

/// <summary>
/// One file for an appeal, in one request (24 Dec 2026): the only upload that a suspended member may make.
/// <para>
/// <b>It takes the file and nothing about it.</b> What kind of file it is, and what may have it, are the same for every
/// one of them: a private review file, for an appeal. A caller has nothing to say about either, so there is no field to
/// say it in.
/// </para>
/// <para>
/// Everything else is as for <see cref="DirectUploadCommand"/>: the same checks of the bytes, the same limits for a
/// review file, and the same sweep for one that nothing takes.
/// </para>
/// </summary>
[Auditable]
[Transactional(Reason =
    "As for a direct upload: the asset and its processing job land together, or the stored object is an " +
    "orphan the sweeper collects.")]
[RequirePolicy(MediaPolicies.UploadForAppeal)]
public sealed record UploadForAppealCommand : ICommand<MediaAssetResponse>
{
    public required string ContentType { get; init; }

    public required string FileName { get; init; }

    public required Stream Content { get; init; }
}
