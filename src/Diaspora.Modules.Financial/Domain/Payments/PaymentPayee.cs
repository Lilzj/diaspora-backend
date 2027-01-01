using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;

namespace Diaspora.Modules.Financial.Domain.Payments;

/// <summary>Whoever a direct payment goes to.</summary>
/// <param name="AccountId">Their financial account. The money goes into its everyday wallet.</param>
/// <param name="OwnerId">Whose account it is.</param>
/// <param name="OwnerType">What kind of owner that is.</param>
public sealed record PaymentPayee(FinancialAccountId AccountId, Guid OwnerId, FinancialAccountType OwnerType);
