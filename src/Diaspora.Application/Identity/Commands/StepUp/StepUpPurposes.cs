using Diaspora.Application.Abstractions;
using Diaspora.Domain.Identity.Verification;

namespace Diaspora.Application.Identity.Commands.StepUp;

/// <summary>
/// What a code is for, by what it was asked for. One purpose for each scope, so that a code confirms the
/// one thing its text names.
/// </summary>
public static class StepUpPurposes
{
    public static OtpPurpose For(string scope) => scope switch
    {
        StepUpScopes.Withdrawal => OtpPurpose.Withdrawal,
        StepUpScopes.PayoutDestination => OtpPurpose.PayoutDestination,
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "No code confirms this.")
    };
}
