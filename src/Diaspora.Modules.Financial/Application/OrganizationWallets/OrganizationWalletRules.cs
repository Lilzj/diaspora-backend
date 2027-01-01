using Diaspora.Modules.Financial.Extensibility.Organizations;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.OrganizationWallets;

/// <summary>
/// Who takes money out of an organization's wallet (1 Jan 2027). Everybody who runs it sees what it has, and only an owner
/// takes it out. The page says the same as the refusal, because both ask here.
/// </summary>
internal static class OrganizationWalletRules
{
    /// <summary>The same for one that does not exist, so that asking does not tell which of them do.</summary>
    public static Error NotFound => Error.NotFound(
        FinancialErrorCodes.OrganizationWalletNotFound, "That wallet does not exist.");

    /// <summary>Why somebody who may see the money may not take it out now, or null when they may.</summary>
    public static Error? WhyNotTakeOut(OrganizationMoneyRights rights)
    {
        if (!rights.MayTakeOut)
        {
            return Error.Forbidden(
                FinancialErrorCodes.OrganizationWalletOwnerOnly, "Only an owner can take money out of this wallet.");
        }

        return rights.IsSuspended
            ? Error.Conflict(
                FinancialErrorCodes.OrganizationWalletSuspended,
                "Money cannot be taken out while the organisation is suspended.")
            : null;
    }
}
