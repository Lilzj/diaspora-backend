using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Agreements;

namespace Diaspora.Application.Identity.Legal;

/// <summary>The texts and the records of them, as the API answers with them.</summary>
internal static class LegalAnswers
{
    public static LegalDocumentSummaryResponse Summary(LegalText text) => new()
    {
        Document = text.Document,
        Title = text.Title,
        Version = text.Version,
        AppliesFrom = text.AppliesFrom,
        IsDraft = text.IsDraft
    };

    public static LegalDocumentResponse InFull(LegalText text) => new()
    {
        Document = text.Document,
        Title = text.Title,
        Version = text.Version,
        AppliesFrom = text.AppliesFrom,
        IsDraft = text.IsDraft,
        Introduction = text.Introduction,
        Sections =
        [
            .. text.Sections.Select(section => new LegalDocumentSectionResponse
            {
                Heading = section.Heading,
                Paragraphs = section.Paragraphs
            })
        ]
    };

    public static AgreementsResponse Of(IReadOnlyList<MemberAgreement> agreed, ILegalTexts texts) => new()
    {
        Agreed =
        [
            .. agreed.Select(record =>
            {
                var text = texts.Find(record.Document, record.Version);

                return new AgreementResponse
                {
                    Document = record.Document,
                    Title = text?.Title ?? record.Document,
                    Version = record.Version,
                    IsDraft = text?.IsDraft ?? false,
                    AgreedAt = record.AgreedAt,
                    Where = record.Place
                };
            })
        ],
        Waiting = [.. texts.WaitingFor(agreed).Select(Summary)]
    };
}
