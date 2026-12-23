using Diaspora.Application.Abstractions;
using Diaspora.Application.Identity.Legal;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Application.Identity.Queries.Legal;

/// <summary>Which version of the Terms and of the Privacy Policy applies today, without the words.</summary>
[AllowAnonymous(
    "Read by somebody deciding whether to make an account, so there is nobody to authenticate. The same answer for everybody.")]
public sealed record GetCurrentLegalDocumentsQuery : IQuery<IReadOnlyList<LegalDocumentSummaryResponse>>;

/// <summary>One version of the Terms or of the Privacy Policy, word for word.</summary>
[AllowAnonymous(
    "Read by somebody deciding whether to make an account, so there is nobody to authenticate. The same answer for everybody.")]
public sealed record GetLegalDocumentQuery(string Document, string Version) : IQuery<LegalDocumentResponse>;

public sealed class GetCurrentLegalDocumentsQueryHandler
    : IQueryHandler<GetCurrentLegalDocumentsQuery, IReadOnlyList<LegalDocumentSummaryResponse>>
{
    private readonly ILegalTexts _texts;

    public GetCurrentLegalDocumentsQueryHandler(ILegalTexts texts)
    {
        _texts = texts;
    }

    public Task<Result<IReadOnlyList<LegalDocumentSummaryResponse>>> Handle(
        GetCurrentLegalDocumentsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success<IReadOnlyList<LegalDocumentSummaryResponse>>(
            [.. _texts.Current().Select(LegalAnswers.Summary)]));
}

/// <summary>Any version, and not only the one that applies: a member may look up what they once agreed to.</summary>
public sealed class GetLegalDocumentQueryHandler : IQueryHandler<GetLegalDocumentQuery, LegalDocumentResponse>
{
    private readonly ILegalTexts _texts;

    public GetLegalDocumentQueryHandler(ILegalTexts texts)
    {
        _texts = texts;
    }

    public Task<Result<LegalDocumentResponse>> Handle(
        GetLegalDocumentQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.FromResult(_texts.Find(request.Document, request.Version) is { } text
            ? Result.Success(LegalAnswers.InFull(text))
            : Result.Failure<LegalDocumentResponse>(LegalErrors.TextNotFound));
    }
}
