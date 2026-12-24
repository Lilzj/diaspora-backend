namespace Diaspora.Contracts.Media.V1;

/// <summary>
/// The reference roles the frontend contract report found in use.
/// <para>
/// Not a closed set — <c>MediaReference</c> accepts any slug, because a vertical that
/// needs <c>menu-photo</c> should not need a Media release to get it. These are the names the
/// existing client already implies, published so that Housing and Marketplace do not invent
/// <c>cover</c>, <c>coverImage</c> and <c>cover_photo</c> independently — which is precisely
/// what the client did across its thirty-one media fields.
/// </para>
/// </summary>
public static class MediaReferenceRoles
{
    /// <summary>Client names unified: <c>avatarUrl</c>, <c>avatar</c>, <c>profilePhoto</c>.</summary>
    public const string Avatar = "avatar";

    /// <summary>Client names unified: <c>coverImage</c>, <c>coverImageUrl</c>, <c>coverPhoto</c>.</summary>
    public const string Cover = "cover";

    public const string Logo = "logo";

    /// <summary>Client names unified: <c>gallery[]</c>, <c>thumbnails[]</c>, <c>imageUrls[]</c>.</summary>
    public const string Gallery = "gallery";

    public const string Attachment = "attachment";

    /// <summary>Client names unified: <c>documentUrl</c>, <c>documentUri</c>.</summary>
    public const string Document = "document";

    /// <summary>The facematch capture in the diaspora verification wizard.</summary>
    public const string Selfie = "selfie";

    public const string Banner = "banner";

    public const string FloorPlan = "floor-plan";

    /// <summary>An image embedded in a guide or article body.</summary>
    public const string Inline = "inline";

    /// <summary>
    /// What an organisation was asked to prove itself with. Shown to nobody, whatever it is attached to, and deleted
    /// with the member who uploaded it (23 Dec 2026).
    /// </summary>
    public const string VerificationEvidence = "verificationevidence";

    /// <summary>
    /// What a member uploaded for an appeal, from the moment it is uploaded (24 Dec 2026). Nothing else takes such a
    /// file: a suspended member may add photos to an appeal, and to nothing they still run.
    /// </summary>
    public const string Appeal = "appeal";
}
