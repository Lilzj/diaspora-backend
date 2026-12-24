using Diaspora.Application.Abstractions;
using Diaspora.Application.Exceptions;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Mapping;
using Diaspora.Application.Identity.Models;
using Diaspora.Application.Identity.Services;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Sessions;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.Verification;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Diaspora.SharedKernel.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Diaspora.Application.Identity.Commands.PhoneChange;

/// <summary>
/// Asks to move the signed-in member's account to another phone number. Backs
/// <c>POST /auth/phone/change</c> (20 Dec 2026).
/// <para>
/// <b>Nothing changes here.</b> The number on the account stays as it is until the code sent to the
/// new number is entered (<see cref="ConfirmPhoneChangeCommand"/>).
/// </para>
/// </summary>
[Auditable(Action = "identity.user.phone-change-requested")]
[RequirePermission("identity:profile:update")]
public sealed record RequestPhoneChangeCommand : ICommand<OtpChallengeResponse>
{
    public required string PhoneNumber { get; init; }

    public required string CurrentPassword { get; init; }
}

/// <summary>
/// Confirms a phone change with the code sent to the new number. Backs
/// <c>POST /auth/phone/change/confirm</c>.
/// <para>
/// Signed in, where the email change's confirmation is anonymous: that one is a link a mail client
/// may open anywhere, and this is a code typed into the app that asked for it. The session is also
/// what lets the account's owner stop a change somebody else asked for — changing the password
/// signs every other session out, and with it the one that would have confirmed.
/// </para>
/// </summary>
[Auditable(Action = "identity.user.phone-changed")]
[RequirePermission("identity:profile:update")]
public sealed record ConfirmPhoneChangeCommand : ICommand<PhoneIdentityResponse>
{
    public required string PhoneNumber { get; init; }

    public required string Code { get; init; }
}

/// <summary>The request rules.</summary>
internal static class PhoneChangeRules
{
    /// <summary>
    /// Password attempts per member, as <c>EmailChangeRules</c> allows. The route checks a password,
    /// so it is a way to guess one from a stolen session; this bounds it the way sign-in is bounded.
    /// Spent before the password is read, so a wrong guess costs the same as a right one.
    /// </summary>
    public const int AttemptLimit = 5;

    public static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(15);

    public static string AttemptKey(Guid userId) => $"phone-change-attempts:{userId:N}";
}

/// <summary>
/// Sends a code to the new number, and tells the account's email address it was asked for.
/// <para>
/// <b>Not an enumeration oracle.</b> Whether another account already holds the new number changes
/// one thing: no code is sent. The answer has the same status and the same body, because it is
/// built from a challenge that was stored, counted against the same budget and superseded the same
/// way a real one is (<see cref="IOtpChallengeService.IssueDecoyAsync"/>). The account is emailed
/// the same notice and the same security event is written. What is left to tell the two apart is
/// the SMS provider's round trip, which only a real code makes.
/// </para>
/// <para>
/// <b>The holder of a taken number is told nothing.</b> The email change tells the owner of a taken
/// address that somebody tried to use it. The SMS layer has no message to send but a code, and a
/// text any member could have the platform send to any registered number, at the platform's cost,
/// is not one to add for this.
/// </para>
/// </summary>
public sealed class RequestPhoneChangeCommandHandler
    : ICommandHandler<RequestPhoneChangeCommand, OtpChallengeResponse>
{
    private readonly IUserRepository _users;
    private readonly ICurrentIdentityContext _current;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IOtpChallengeService _otpChallenges;
    private readonly IPhoneChangeMailer _mailer;
    private readonly ISubjectRateLimiter _limiter;
    private readonly ISecurityEventWriter _securityEvents;
    private readonly IIdentityPolicyProvider _policies;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ILogger<RequestPhoneChangeCommandHandler> _logger;

    public RequestPhoneChangeCommandHandler(
        IUserRepository users,
        ICurrentIdentityContext current,
        IPasswordHasher passwordHasher,
        IOtpChallengeService otpChallenges,
        IPhoneChangeMailer mailer,
        ISubjectRateLimiter limiter,
        ISecurityEventWriter securityEvents,
        IIdentityPolicyProvider policies,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<RequestPhoneChangeCommandHandler> logger)
    {
        _users = users;
        _current = current;
        _passwordHasher = passwordHasher;
        _otpChallenges = otpChallenges;
        _mailer = mailer;
        _limiter = limiter;
        _securityEvents = securityEvents;
        _policies = policies;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
    }

    public async Task<Result<OtpChallengeResponse>> Handle(
        RequestPhoneChangeCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_current.UserId is not { } userId)
        {
            return Result.Failure<OtpChallengeResponse>(UserErrors.InvalidCredentials);
        }

        var user = await _users.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<OtpChallengeResponse>(UserErrors.NotFound);
        }

        var attempts = await _limiter.AcquireAsync(
            PhoneChangeRules.AttemptKey(userId.Value), PhoneChangeRules.AttemptLimit, PhoneChangeRules.AttemptWindow,
            cancellationToken);
        if (!attempts.IsAllowed)
        {
            var wait = Math.Max(1, (int)Math.Ceiling(attempts.RetryAfter.TotalSeconds));
            throw new RateLimitException(wait, "Too many attempts. Please wait before trying again.");
        }

        if (_passwordHasher.Verify(user.PasswordHash, request.CurrentPassword) == PasswordVerificationOutcome.Failed)
        {
            await _securityEvents.WriteAsync(new SecurityEventDraft
            {
                UserId = user.Id,
                SessionId = _current.SessionId,
                Type = SecurityEventType.LoginFailed,
                Severity = SecurityEventSeverity.Warning,
                Description = "Phone number change attempted with an incorrect current password."
            }, cancellationToken);

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure<OtpChallengeResponse>(UserErrors.IncorrectCurrentPassword);
        }

        // Read as registration reads it, so "+44 7700-900123" is the number registration would have
        // stored for it, and the comparisons below compare like with like.
        if (!PhoneNumber.TryCreate(request.PhoneNumber, out var newNumber) || newNumber is null)
        {
            return Result.Failure<OtpChallengeResponse>(Error.Validation(
                nameof(request.PhoneNumber), "Enter a valid international phone number."));
        }

        if (user.PhoneNumber == newNumber)
        {
            return Result.Failure<OtpChallengeResponse>(UserErrors.PhoneChangeSameNumber);
        }

        var taken = await _users.ExistsByPhoneNumberAsync(newNumber, cancellationToken);

        var challenge = taken
            ? await _otpChallenges.IssueDecoyAsync(user, OtpPurpose.PhoneChange, newNumber, cancellationToken)
            : await _otpChallenges.IssueAsync(user, OtpPurpose.PhoneChange, newNumber, cancellationToken);

        if (challenge.IsFailure)
        {
            // Saved before returning, as step-up's request is: a failed issue still spent budget and
            // still superseded the outstanding code.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure<OtpChallengeResponse>(challenge.Error);
        }

        var masked = newNumber.Masked;

        // Only to an address the member has proved is theirs. An unconfirmed one may belong to
        // somebody else, and this notice names the account's next number, however masked. An
        // account with none is not emailed; the completion notice follows the same rule. Unlike the
        // email change, a deployment with no email transport still changes numbers: the proof is the
        // text to the new one, and the notice is what it cannot send.
        if (user.IsEmailVerified && _mailer.IsConfigured)
        {
            var noticed = await _mailer.SendNoticeAsync(new PhoneChangeNotice
            {
                Address = user.Email!.Value,
                MaskedNewNumber = masked,
                Stage = PhoneChangeNoticeStage.Requested,
                CodeExpiresAt = challenge.Value.ExpiresAt,
                Language = user.PreferredLanguage.Value
            }, cancellationToken);

            if (!noticed)
            {
                _logger.LogWarning("The phone-change notice to the email address of {UserId} was not accepted.", userId.Value);
            }
        }

        await _securityEvents.WriteAsync(new SecurityEventDraft
        {
            UserId = user.Id,
            SessionId = _current.SessionId,
            Type = SecurityEventType.PhoneChangeRequested,
            Severity = SecurityEventSeverity.Notice,
            Description = $"Phone number change to {masked} requested; nothing changes until it is confirmed."
        }, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(OtpChallengeResponseFactory.Create(
            challenge.Value, _clock.UtcNow, _policies.Current.Otp.ResendCooldown));
    }
}

/// <summary>
/// Makes the change a code was sent for, once, and only to the number it was sent to.
/// <para>
/// The code is checked before anything is said about the number. So the one person told that the
/// number went to another account in the meantime is the person whose phone received the code, as
/// the email change tells only the holder of its link. A code for another number, another purpose or
/// another member is answered as no code outstanding, and the attempt limits are the OTP service's.
/// </para>
/// </summary>
public sealed class ConfirmPhoneChangeCommandHandler
    : ICommandHandler<ConfirmPhoneChangeCommand, PhoneIdentityResponse>
{
    private readonly IUserRepository _users;
    private readonly BannedContactCheck _banned;
    private readonly ICurrentIdentityContext _current;
    private readonly IOtpChallengeService _otpChallenges;
    private readonly IPhoneChangeMailer _mailer;
    private readonly ISessionRevocationService _revocation;
    private readonly ISecurityEventWriter _securityEvents;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ILogger<ConfirmPhoneChangeCommandHandler> _logger;

    public ConfirmPhoneChangeCommandHandler(
        IUserRepository users,
        BannedContactCheck banned,
        ICurrentIdentityContext current,
        IOtpChallengeService otpChallenges,
        IPhoneChangeMailer mailer,
        ISessionRevocationService revocation,
        ISecurityEventWriter securityEvents,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<ConfirmPhoneChangeCommandHandler> logger)
    {
        _users = users;
        _banned = banned;
        _current = current;
        _otpChallenges = otpChallenges;
        _mailer = mailer;
        _revocation = revocation;
        _securityEvents = securityEvents;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
    }

    public async Task<Result<PhoneIdentityResponse>> Handle(
        ConfirmPhoneChangeCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_current.UserId is not { } userId)
        {
            return Result.Failure<PhoneIdentityResponse>(UserErrors.InvalidCredentials);
        }

        var user = await _users.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<PhoneIdentityResponse>(UserErrors.NotFound);
        }

        if (!PhoneNumber.TryCreate(request.PhoneNumber, out var newNumber) || newNumber is null)
        {
            return Result.Failure<PhoneIdentityResponse>(Error.Validation(
                nameof(request.PhoneNumber), "Enter a valid international phone number."));
        }

        // Already the number on the account, which is also what a confirmation sent again after it
        // worked finds. Refused in the request's words rather than answered as a success: a 200 here
        // would be one that no code was checked for.
        if (user.PhoneNumber == newNumber)
        {
            return Result.Failure<PhoneIdentityResponse>(UserErrors.PhoneChangeSameNumber);
        }

        var verification = await _otpChallenges.VerifyAsync(
            user, OtpPurpose.PhoneChange, newNumber, request.Code, cancellationToken);

        if (verification.IsFailure)
        {
            await _securityEvents.WriteAsync(new SecurityEventDraft
            {
                UserId = user.Id,
                SessionId = _current.SessionId,
                Type = verification.Error == OtpErrors.AttemptLimitReached
                    ? SecurityEventType.OtpAttemptLimitReached
                    : SecurityEventType.OtpVerificationFailed,
                Severity = SecurityEventSeverity.Warning,
                Description = verification.Error.Code
            }, cancellationToken);

            // Saved: the attempt a wrong code costs is what makes six digits safe.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure<PhoneIdentityResponse>(verification.Error);
        }

        // Again now, because the number may have been registered since the code was sent.
        if (await _users.ExistsByPhoneNumberAsync(newNumber, cancellationToken))
        {
            // The code is spent either way: it was answered correctly, and a correct answer must not
            // be presentable twice.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure<PhoneIdentityResponse>(UserErrors.PhoneAlreadyRegistered);
        }

        // Whoever had it deleted their account while they were suspended. Told here and not when the code was asked
        // for, to the one person who has the phone. The code is spent, as above.
        if (await _banned.HoldsAsync(newNumber, cancellationToken))
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure<PhoneIdentityResponse>(UserErrors.PhoneNotAccepted);
        }

        var now = _clock.UtcNow;

        var changed = user.ChangePhoneNumber(newNumber, now);
        if (changed.IsFailure)
        {
            return Result.Failure<PhoneIdentityResponse>(changed.Error);
        }

        _users.Update(user);

        // Codes already sent to the old number stop working, and the next one asked for goes here.
        await _otpChallenges.RetireOutstandingAsync(user, cancellationToken);

        // Every session but this one, by the email change's reasoning. The phone is where step-up
        // codes for payouts go, and where recovery codes go when email cannot carry them, so moving
        // it moves a credential: whoever is in the account on another device is signed out, and
        // the member who made the change stays signed in where they made it.
        var revoked = _current.SessionId is { } kept
            ? await _revocation.RevokeAllExceptAsync(user.Id, kept, SessionRevocationReason.PhoneChanged, now, cancellationToken)
            : await _revocation.RevokeAllAsync(user.Id, SessionRevocationReason.PhoneChanged, now, cancellationToken);

        var masked = newNumber.Masked;

        await _securityEvents.WriteAsync(new SecurityEventDraft
        {
            UserId = user.Id,
            SessionId = _current.SessionId,
            Type = SecurityEventType.PhoneChanged,
            Severity = SecurityEventSeverity.Notice,
            Description = $"Phone number changed to {masked} and verified; {revoked} other session(s) revoked."
        }, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // As at the request: only to a confirmed address, and an account with none is not emailed.
        if (user.IsEmailVerified && _mailer.IsConfigured)
        {
            var noticed = await _mailer.SendNoticeAsync(new PhoneChangeNotice
            {
                Address = user.Email!.Value,
                MaskedNewNumber = masked,
                Stage = PhoneChangeNoticeStage.Completed,
                Language = user.PreferredLanguage.Value
            }, cancellationToken);

            if (!noticed)
            {
                _logger.LogWarning("The phone-changed notice to the email address of {UserId} was not accepted.", user.Id.Value);
            }
        }

        return Result.Success(Status(user));
    }

    private static PhoneIdentityResponse Status(User user) => new()
    {
        PhoneNumber = user.PhoneNumber.Masked,
        IsVerified = user.IsPhoneVerified,
        VerifiedAt = user.Security.PhoneVerifiedAt
    };
}
