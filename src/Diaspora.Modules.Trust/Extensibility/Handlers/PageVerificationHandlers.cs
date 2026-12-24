using Diaspora.Modules.Trust.Domain;

namespace Diaspora.Modules.Trust.Extensibility.Handlers;

/// <summary>
/// A check on one page, a home or an item on sale, and not on its owner (24 Dec 2026).
/// <para>
/// <b>Some papers prove the claim, and others only add to it.</b> One of <see cref="EnoughAlone"/> has to be there.
/// </para>
/// <para>
/// <b>It is worth nothing to its owner:</b> no points, and no badge (<see cref="MemberVerification.IsAboutAPage"/>).
/// </para>
/// </summary>
public abstract class PageVerificationHandler : VerificationTypeHandlerBase
{
    public override VerificationAsker WhoMayAsk => VerificationAsker.Member;

    public override TimeSpan ReviewSla => TimeSpan.FromDays(5);

    public abstract override string WhatProvesIt { get; }

    /// <summary>The documents that each prove the claim without another one.</summary>
    protected abstract IReadOnlyCollection<VerificationDocumentType> EnoughAlone { get; }

    /// <summary>
    /// One sentence whatever is wrong, a paper too few or one that says nothing about the page, because what to do about
    /// it is the same.
    /// </summary>
    public override IReadOnlyCollection<string> Validate(VerificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var papers = request.Documents.Select(document => document.DocumentType).ToList();

        return papers.All(AcceptedDocuments.Contains) && papers.Any(EnoughAlone.Contains)
            ? []
            : [$"We cannot check this with what you sent. {WhatProvesIt}"];
    }
}

/// <summary>
/// Whether a home is its landlord's to let.
/// <para>
/// <b>The platform's owner chose the papers</b> on 24 Dec 2026. The tax has to be one that only owners pay: a tenant
/// usually has a UK council tax bill, so that one would let anybody badge the home they rent.
/// </para>
/// </summary>
public sealed class HousingListingVerificationHandler : PageVerificationHandler
{
    public override VerificationType Type => VerificationType.HousingListing;

    public override string WhatProvesIt =>
        "Any one of these is enough: a title deed, a tenancy or management agreement that allows the landlord to let "
        + "the home, or a bill for a tax that only owners pay. UK council tax does not count, because tenants pay it. "
        + "A water or electricity bill can be added, but is never enough alone.";

    protected override IReadOnlyCollection<VerificationDocumentType> EnoughAlone =>
    [
        VerificationDocumentType.TitleDeed,
        VerificationDocumentType.AgreementAllowingLetting,
        VerificationDocumentType.OwnerOnlyTaxBill
    ];

    public override IReadOnlyCollection<VerificationDocumentType> AcceptedDocuments =>
        [.. EnoughAlone, VerificationDocumentType.UtilityBill];
}

/// <summary>
/// Whether an item on sale is its seller's.
/// <para>
/// <b>The platform's owner decided</b> on 24 Dec 2026 that a photo of the serial number is never enough alone. Whoever
/// holds the item can take one, so it says nothing about whose it is.
/// </para>
/// </summary>
public sealed class MarketplaceListingVerificationHandler : PageVerificationHandler
{
    public override VerificationType Type => VerificationType.MarketplaceListing;

    public override string WhatProvesIt =>
        "A receipt or a registration certificate is enough. A photo of the serial number can be added, but is never "
        + "enough alone.";

    protected override IReadOnlyCollection<VerificationDocumentType> EnoughAlone =>
        [VerificationDocumentType.ProofOfOwnership];

    public override IReadOnlyCollection<VerificationDocumentType> AcceptedDocuments =>
        [.. EnoughAlone, VerificationDocumentType.SerialNumberPhoto];
}
