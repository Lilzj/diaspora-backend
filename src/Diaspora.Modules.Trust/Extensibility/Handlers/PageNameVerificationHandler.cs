using Diaspora.Modules.Trust.Domain;

namespace Diaspora.Modules.Trust.Extensibility.Handlers;

/// <summary>
/// Whether the name on a landlord's or a seller's page may stand beside a badge.
/// <para>
/// <b>The platform's owner decided</b> on 24 Dec 2026 that a person reads the name before the page is verified, and again
/// after a change. Who is behind the page has been checked by then, so nobody sends their papers a second time.
/// </para>
/// <para>
/// A reviewer who cannot tell whose name it is asks for a paper that shows it, which is what the documents are for.
/// </para>
/// </summary>
public sealed class PageNameVerificationHandler : VerificationTypeHandlerBase
{
    public override VerificationType Type => VerificationType.PageName;

    public override VerificationAsker WhoMayAsk => VerificationAsker.Member;

    public override bool RequiresDocument => false;

    /// <summary>The page has no badge until somebody has read it, so it waits no longer than an identity check.</summary>
    public override TimeSpan ReviewSla => TimeSpan.FromHours(24);

    public override string WhatProvesIt =>
        "The name has to be the person's or the business's own, or a trading name that nobody would take for somebody "
        + "else. If the reviewer cannot tell, they ask for a document that shows it.";

    public override IReadOnlyCollection<VerificationDocumentType> AcceptedDocuments =>
    [
        VerificationDocumentType.Passport,
        VerificationDocumentType.NationalId,
        VerificationDocumentType.DriverLicense,
        VerificationDocumentType.ResidencePermit,
        VerificationDocumentType.WorkPermit,
        VerificationDocumentType.StudentPermit,
        VerificationDocumentType.BusinessRegistration,
        VerificationDocumentType.OrganizationDocument
    ];

    public override IReadOnlyCollection<string> Validate(VerificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return request.SubjectName is null
            ? [.. base.Validate(request), "This check has to say which name it is about."]
            : base.Validate(request);
    }
}
