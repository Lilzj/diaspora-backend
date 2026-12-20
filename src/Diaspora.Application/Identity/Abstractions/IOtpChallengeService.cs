using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.Verification;
using Diaspora.SharedKernel.Results;
using Diaspora.SharedKernel.ValueObjects;

namespace Diaspora.Application.Identity.Abstractions;

/// <summary>
/// Issues, resends and redeems one-time codes.
/// <para>
/// Registration, resend, forgot-password and reset all need the same careful sequence:
/// supersede outstanding codes, generate, hash, persist, deliver — and unwind if delivery
/// fails. Centralising it means the retry budget and cooldown cannot be enforced in one
/// flow and forgotten in another.
/// </para>
/// </summary>
public interface IOtpChallengeService
{
    /// <summary>
    /// Issues a fresh challenge, superseding any outstanding one for the same purpose.
    /// </summary>
    Task<Result<OtpChallenge>> IssueAsync(
        User user,
        OtpPurpose purpose,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Issues a fresh challenge whose code goes to <paramref name="destination"/> instead of the
    /// number on the account, superseding any outstanding one for the same purpose (20 Dec 2026).
    /// <para>
    /// For a code that proves the member holds a number that is not on the account yet. The
    /// challenge is bound to that number, so its code can only ever confirm that number: see
    /// <see cref="VerifyAsync(User, OtpPurpose, PhoneNumber, string, CancellationToken)"/>.
    /// </para>
    /// </summary>
    Task<Result<OtpChallenge>> IssueAsync(
        User user,
        OtpPurpose purpose,
        PhoneNumber destination,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Does what <see cref="IssueAsync(User, OtpPurpose, PhoneNumber, CancellationToken)"/> does
    /// except send the code: the issue budget is spent, the outstanding challenge is superseded,
    /// and a challenge is stored whose code nobody is ever told.
    /// <para>
    /// For a request whose answer must not say whether a number is free. Its challenge looks and
    /// counts like a real one — same budget, same expiry, same attempts — so the response built
    /// from it, and every request after it, is the one a real code would have produced. Nothing
    /// can redeem it but a guess, and a guess is bounded by the same attempts as any other.
    /// </para>
    /// <para>
    /// Answers as a real issue would where the deployment can carry no code at all, so a host with
    /// no transport refuses both kinds of request alike.
    /// </para>
    /// </summary>
    Task<Result<OtpChallenge>> IssueDecoyAsync(
        User user,
        OtpPurpose purpose,
        PhoneNumber destination,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Supersedes every outstanding challenge the member has, whatever its purpose. For when the
    /// number they were sent to stops being the member's: a code that went to the old number
    /// stops working, and the next one asked for goes to the new number.
    /// </summary>
    Task RetireOutstandingAsync(User user, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resends the outstanding challenge, subject to its cooldown and resend budget.
    /// Issues a new challenge if none is outstanding.
    /// </summary>
    Task<Result<OtpChallenge>> ResendAsync(
        User user,
        OtpPurpose purpose,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Redeems a code. Consumes an attempt on failure, which is what makes a short
    /// numeric code safe.
    /// </summary>
    Task<Result<OtpChallenge>> VerifyAsync(
        User user,
        OtpPurpose purpose,
        string code,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Redeems a code against the member's latest challenge for <paramref name="purpose"/>, and only
    /// if that challenge was sent to <paramref name="destination"/> (20 Dec 2026).
    /// <para>
    /// A latest challenge sent to another number is answered as no code outstanding, and costs no
    /// attempt, because the code typed is never compared with it. Otherwise attempts are counted
    /// exactly as in <see cref="VerifyAsync(User, OtpPurpose, string, CancellationToken)"/>.
    /// </para>
    /// </summary>
    Task<Result<OtpChallenge>> VerifyAsync(
        User user,
        OtpPurpose purpose,
        PhoneNumber destination,
        string code,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Redeems a code for a caller nobody has identified yet, such as the anonymous sign-in route.
    /// <para>
    /// Attempts are counted exactly as in <see cref="VerifyAsync(User, OtpPurpose, string, CancellationToken)"/>. The difference is what the answer
    /// says. Anyone can post any code against any registered number, so a challenge's state (none
    /// outstanding, already used, expired, locked) is disclosed only to a caller whose code matches
    /// it. Everyone else is told the code is incorrect, which is what an unregistered number is told.
    /// </para>
    /// </summary>
    Task<Result<OtpChallenge>> VerifyForAnonymousCallerAsync(
        User user,
        OtpPurpose purpose,
        string code,
        CancellationToken cancellationToken = default);
}
