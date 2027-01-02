using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;

namespace Diaspora.Modules.Financial.Application.Consumers.Trust;

/// <summary>
/// Activates a member's financial identity when Trust approves them.
/// <para>
/// <b>Verification is Trust's word to give.</b> The Financial Platform is told of a decision through a published
/// contract, and asks one thing through another before it lifts a restriction. It references neither Identity nor Trust.
/// </para>
/// <para>
/// <b>A partial approval does not activate anything.</b> <c>Partial</c> means Trust approved some of
/// what was submitted; money is the surface where "some" is not enough.
/// </para>
/// <para>
/// <b>A member who has been erased is not activated, and gets no account either (22 Dec 2026, PR 6).</b> An
/// approval can be decided, or only delivered, after the account it was about has gone.
/// </para>
/// <para>
/// <b>Only an approval that verifies the member lifts a restriction.</b> The account was restricted because they
/// lost that, and a confirmed email address or a check on their business does not give it back. An account that
/// was never restricted opens on any whole approval, a confirmed phone number included, which is how a new member
/// comes to use money.
/// </para>
/// <para>
/// <b>And only while such a check stands (2 Jan 2027).</b> The news of two checks can arrive in either order, so this
/// one may be heard after the last of them was withdrawn.
/// </para>
/// </summary>
public sealed class VerificationApprovedConsumer
    : IntegrationEventHandler<VerificationApprovedIntegrationEvent>
{
    private readonly IFinancialAccountRepository _accounts;
    private readonly FinancialIdentityService _identities;
    private readonly IMemberVerificationReader _checks;
    private readonly IUnitOfWork _unitOfWork;

    public VerificationApprovedConsumer(
        IFinancialAccountRepository accounts,
        FinancialIdentityService identities,
        IMemberVerificationReader checks,
        IUnitOfWork unitOfWork)
    {
        _accounts = accounts;
        _identities = identities;
        _checks = checks;
        _unitOfWork = unitOfWork;
    }

    protected override async Task HandleAsync(
        VerificationApprovedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.Partial)
        {
            return;
        }

        var account = await _accounts.FindByOwnerAsync(
            integrationEvent.UserId, FinancialAccountType.Personal, cancellationToken)
            ?? await _identities.TryGetOrCreateAsync(
                integrationEvent.UserId,
                FinancialAccountType.Personal,
                countryCode: integrationEvent.TargetCountry,
                cancellationToken: cancellationToken);

        if (account is null || account.Status is FinancialAccountStatus.Active or FinancialAccountStatus.Closed)
        {
            return;
        }

        // True, and not merely "not false". A message written before Trust said so carries null, and with money
        // the unknown case keeps the stricter reading.
        if (account.Status == FinancialAccountStatus.Restricted
            && (integrationEvent.VerifiesMember != true
                || !await _checks.IsVerifiedAsync(integrationEvent.UserId, cancellationToken)))
        {
            return;
        }

        await _identities.ActivateAsync(account, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
