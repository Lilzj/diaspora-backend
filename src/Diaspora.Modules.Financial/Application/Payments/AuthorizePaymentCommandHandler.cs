using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Campaigns;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Payments;

/// <summary>Authorises a payment through whichever adapter can take it.</summary>
public sealed class AuthorizePaymentCommandHandler
    : ICommandHandler<AuthorizePaymentCommand, PaymentIntentResponse>
{
    private readonly IPaymentIntentRepository _intents;
    private readonly IDonationRepository _donations;
    private readonly IDonationCauseRepository _causes;
    private readonly RestingFundraisers _resting;
    private readonly PaymentProcessor _processor;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly IClock _clock;
    private readonly IUnitOfWork _unitOfWork;

    public AuthorizePaymentCommandHandler(
        IPaymentIntentRepository intents,
        IDonationRepository donations,
        IDonationCauseRepository causes,
        RestingFundraisers resting,
        PaymentProcessor processor,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IClock clock,
        IUnitOfWork unitOfWork)
    {
        _intents = intents;
        _donations = donations;
        _causes = causes;
        _resting = resting;
        _processor = processor;
        _authorization = authorization;
        _currencies = currencies;
        _clock = clock;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<PaymentIntentResponse>> Handle(
        AuthorizePaymentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(caller.Error);
        }

        var intent = await _intents.FindAsync(
            PaymentIntentId.From(command.PaymentIntentId), cancellationToken);

        if (intent is null || intent.PayerUserId != caller.Value)
        {
            return Result.Failure<PaymentIntentResponse>(Error.NotFound(
                FinancialErrorCodes.PaymentIntentNotFound, "That payment does not exist."));
        }

        if (intent.HasExpired(_clock.UtcNow))
        {
            return Result.Failure<PaymentIntentResponse>(Error.Conflict(
                FinancialErrorCodes.PaymentIntentExpired, "That payment has expired. Start again."));
        }

        if (!await IsStillWantedAsync(intent, cancellationToken))
        {
            return Result.Failure<PaymentIntentResponse>(Error.Conflict(
                FinancialErrorCodes.CauseInactive, "That cause is no longer taking support."));
        }

        Result<PaymentIntent> authorized;

        try
        {
            authorized = await _processor.AuthorizeAsync(
                intent, command.ClientContext, cancellationToken);
        }
        catch (DomainException exception)
        {
            return Result.Failure<PaymentIntentResponse>(
                Error.Conflict(exception.Code, exception.Message));
        }

        if (authorized.IsFailure)
        {
            // The failed attempt is still recorded on the aggregate: three declines followed by a
            // success is a different story from one clean success, and it is the story support needs.
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result.Failure<PaymentIntentResponse>(authorized.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var symbol = await _currencies.SymbolAsync(intent.Currency, cancellationToken);

        return Result.Success(FinancialMapper.ToResponse(authorized.Value, symbol));
    }

    /// <summary>
    /// Whether the cause a gift is for still takes any (1 Jan 2027). A gift can be paid days after it was offered, and
    /// the fundraiser can have paused or closed since. Any other payment is wanted as far as this knows, and so is one
    /// that the money was already taken or reserved for.
    /// </summary>
    private async Task<bool> IsStillWantedAsync(PaymentIntent intent, CancellationToken cancellationToken)
    {
        if (intent.Status is not (PaymentIntentStatus.Draft or PaymentIntentStatus.Pending)
            || await _donations.FindByPaymentIntentAsync(intent.Id, cancellationToken) is not { CauseId: { } causeId }
            || await _causes.FindAsync(causeId, cancellationToken) is not { } cause)
        {
            return true;
        }

        return cause.IsActive && !await _resting.RestsAsync(cause, cancellationToken);
    }
}
