using Diaspora.SharedKernel.Results;

namespace Diaspora.Application.Identity.Legal;

/// <summary>The refusals a member can meet about the Terms and the Privacy Policy.</summary>
public static class LegalErrors
{
    public static readonly Error TextNotFound =
        Error.NotFound("Identity.Legal.TextNotFound", "We could not find that text.");

    /// <summary>
    /// The version they agreed to is not the one that applies. Refused rather than recorded, so the app fetches the
    /// text that does and asks about that.
    /// </summary>
    public static readonly Error TextHasChanged = Error.Conflict(
        "Identity.Agreements.TextHasChanged",
        "This text has changed since you opened it. Please read the new version first.");
}
