using Diaspora.Application.Abstractions;
using Diaspora.Modules.Media.Contracts.V1.Requests;
using Diaspora.Modules.Media.Contracts.V1.Responses;

namespace Diaspora.Modules.Media.Application.Assets;

/// <summary>
/// Claims an uploaded asset for an owning entity.
/// <para>
/// The call every vertical makes after saving its own record: "this photograph belongs to
/// housing listing 7f3c…, as its cover". Media stores the pairing and learns nothing else
/// about housing listings.
/// </para>
/// <para>
/// A client may make it too, for something that it may change: see <see cref="OwnerConfirmed"/>.
/// </para>
/// </summary>
[Auditable]
[RequirePolicy(MediaPolicies.Manage)]
public sealed record AttachMediaCommand : ICommand<MediaAssetResponse>
{
    public required AttachMediaRequest Request { get; init; }

    /// <summary>
    /// Whether the module that holds the thing is the one asking, and so has decided already that the caller may
    /// change it (23 Dec 2026).
    /// <para>
    /// False for what comes from a client, and then <see cref="Services.MediaOwnerGate"/> asks. It cannot ask for every
    /// module: most of them say nothing to Media of who may change what they hold, so it would refuse the photograph on
    /// each post and event.
    /// </para>
    /// </summary>
    public bool OwnerConfirmed { get; init; }
}
