using Diaspora.Contracts.Media.V1;

namespace Diaspora.Modules.Media.Extensibility.Access;

/// <summary>
/// The policy for files that are shown on a page: whoever may read the page may see them (23 Dec 2026).
/// <para>
/// An upload is private until the module it was made for says who else may read it. The kinds of page that said nothing
/// had pictures only their uploader could see, on pages that were open to everybody.
/// </para>
/// <para>
/// <b>Ask the rule the page asks, never a copy of it.</b> A page closes for more reasons every year: it is a draft, it
/// was made private, staff took it down, its owner is leaving. A policy that calls the page's own rule closes with it
/// each time. If the rule sits inside the page's handler, move it to where both can call it.
/// </para>
/// <para>
/// <b>Ask the page's own row whether it shows the file.</b> What Media holds is what was said when the file was
/// attached. A picture that has been taken off its page is still attached to it.
/// </para>
/// <para>
/// <b>It says yes or nothing, and there is no way to say no from here.</b> A denial is final, and it would reach a link
/// that somebody was rightly given: a link is opened without a token, so a policy asked at that moment sees a stranger.
/// </para>
/// </summary>
public abstract class PageMediaPolicy : IMediaAccessPolicy
{
    public abstract MediaOwnerType OwnerType { get; }

    public async Task<MediaAccessDecision> EvaluateAsync(
        MediaAccessRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Reading a page is no reason to be able to change its pictures. And what was sent in to be checked is for
        // those who check it, whatever it is attached to and whatever that shows.
        return request.RequestedLevel is MediaAccessLevel.Read
            && request.Role is not MediaReferenceRoles.VerificationEvidence
            && await IsShownToCallerAsync(request, cancellationToken)
                ? MediaAccessDecision.Allow("The caller may read the page that shows this file.")
                : MediaAccessDecision.Abstain();
    }

    /// <summary>
    /// Whether the page shows this file and the caller may read the page.
    /// <para>
    /// Read the page untracked: this runs once for every picture on a screen.
    /// </para>
    /// </summary>
    protected abstract Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken);
}
