using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Consumers.Trust;

/// <summary>
/// Restricts a financial identity when a withdrawn check ends the member's own verification.
/// <para>
/// <b>Only then.</b> Until 22 Dec 2026 any withdrawal did it, so a landlord whose company check was withdrawn
/// could not spend their own money. Trust says which withdrawals end it.
/// </para>
/// <para>
/// <b>And only if nothing verifies them by now (2 Jan 2027).</b> The news of two checks can arrive in either order. One
/// approved after this withdrawal may have been heard before it, when the account was still open and there was nothing
/// to lift.
/// </para>
/// <para>
/// <b>Restricted, not closed, and the difference is the point.</b> A restricted account keeps every
/// balance, still accepts refunds, and cannot spend. Closing it would strand money belonging to
/// somebody whose verification may well be reinstated next week.
/// </para>
/// </summary>
public sealed class VerificationRevokedConsumer
    : IntegrationEventHandler<VerificationRevokedIntegrationEvent>
{
    private readonly IFinancialAccountRepository _accounts;
    private readonly IMemberVerificationReader _checks;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public VerificationRevokedConsumer(
        IFinancialAccountRepository accounts,
        IMemberVerificationReader checks,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _accounts = accounts;
        _checks = checks;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    protected override async Task HandleAsync(
        VerificationRevokedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // False, and not merely "not true". A message written before Trust said so carries null, and with money
        // the unknown case keeps the stricter reading, here and below.
        if (integrationEvent.EndedMemberVerification == false)
        {
            return;
        }

        var account = await _accounts.FindByOwnerAsync(
            integrationEvent.UserId, FinancialAccountType.Personal, cancellationToken);

        // A closed one belonged to somebody who has been erased: there is nothing left to restrict, and the
        // reason would be something new written about them (22 Dec 2026, PR 6).
        if (account is null
            || account.Status is FinancialAccountStatus.Restricted or FinancialAccountStatus.Closed)
        {
            return;
        }

        if (integrationEvent.EndedMemberVerification == true
            && await _checks.IsVerifiedAsync(integrationEvent.UserId, cancellationToken))
        {
            return;
        }

        account.Restrict(
            integrationEvent.Reason ?? "A verification was withdrawn.", _clock.UtcNow);

        _accounts.Update(account);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
