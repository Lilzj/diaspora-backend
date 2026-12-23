using Diaspora.Application.Abstractions;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Legal;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Agreements;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Application.Identity.Commands.Privacy;

/// <summary>What the caller agreed to, and what there is to ask them.</summary>
[RequireAuthentication("The caller's own record of what they agreed to, scoped from the token.")]
public sealed record GetMyAgreementsQuery : IQuery<AgreementsResponse>;

/// <summary>That the caller agrees to the text they were shown.</summary>
[RequireAuthentication("The caller's own agreement. The identity comes from the token, so nobody can agree for somebody else.")]
public sealed record AgreeToLegalDocumentCommand(string Document, string Version) : ICommand<AgreementsResponse>;

public sealed class GetMyAgreementsQueryHandler : IQueryHandler<GetMyAgreementsQuery, AgreementsResponse>
{
    private readonly IMemberAgreementRepository _agreements;
    private readonly ILegalTexts _texts;
    private readonly ICurrentIdentityContext _currentIdentity;

    public GetMyAgreementsQueryHandler(
        IMemberAgreementRepository agreements, ILegalTexts texts, ICurrentIdentityContext currentIdentity)
    {
        _agreements = agreements;
        _texts = texts;
        _currentIdentity = currentIdentity;
    }

    public async Task<Result<AgreementsResponse>> Handle(
        GetMyAgreementsQuery request, CancellationToken cancellationToken) =>
        _currentIdentity.UserId is { } userId
            ? Result.Success(LegalAnswers.Of(await _agreements.ListByUserAsync(userId, cancellationToken), _texts))
            : Result.Failure<AgreementsResponse>(UserErrors.InvalidCredentials);
}

/// <summary>
/// Records that the caller agreed to the version that applies today. Any other version is refused, because the
/// record would say they read something they were not meant to be asked about.
/// </summary>
public sealed class AgreeToLegalDocumentCommandHandler
    : ICommandHandler<AgreeToLegalDocumentCommand, AgreementsResponse>
{
    private readonly IMemberAgreementRepository _agreements;
    private readonly ILegalTexts _texts;
    private readonly ICurrentIdentityContext _currentIdentity;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public AgreeToLegalDocumentCommandHandler(
        IMemberAgreementRepository agreements,
        ILegalTexts texts,
        ICurrentIdentityContext currentIdentity,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _agreements = agreements;
        _texts = texts;
        _currentIdentity = currentIdentity;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<AgreementsResponse>> Handle(
        AgreeToLegalDocumentCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var userId = _currentIdentity.UserId;
        if (userId is null)
        {
            return Result.Failure<AgreementsResponse>(UserErrors.InvalidCredentials);
        }

        var current = _texts.Current().FirstOrDefault(text => text.Document == request.Document);
        if (current is null)
        {
            return Result.Failure<AgreementsResponse>(LegalErrors.TextNotFound);
        }

        if (current.Version != request.Version)
        {
            return Result.Failure<AgreementsResponse>(LegalErrors.TextHasChanged);
        }

        var agreed = await _agreements.ListByUserAsync(userId, cancellationToken);

        // Twice the same is one record, with the date of the first.
        if (!agreed.Any(record => record.Document == current.Document && record.Version == current.Version))
        {
            var agreement = MemberAgreement.Record(
                userId, current.Document, current.Version, MemberAgreement.Places.SignIn, _clock.UtcNow);

            await _agreements.AddAsync(agreement, cancellationToken);

            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            // Two presses at once: neither saw the other's record, and the unique index refused the second. The
            // first is the member's record, so this one is let go and the answer is the same. Reading on is safe
            // because the command is not [Transactional]; inside a transaction PostgreSQL would refuse the read.
            catch (DuplicateRecordException)
            {
                _agreements.Forget(agreement);
            }

            agreed = await _agreements.ListByUserAsync(userId, cancellationToken);
        }

        return Result.Success(LegalAnswers.Of(agreed, _texts));
    }
}
