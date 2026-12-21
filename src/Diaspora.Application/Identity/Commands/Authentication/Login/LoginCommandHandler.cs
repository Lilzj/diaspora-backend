using Diaspora.Application.Abstractions;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Commands.Privacy;
using Diaspora.Application.Identity.Mapping;
using Diaspora.Application.Identity.Models;
using Diaspora.Application.Identity.Validation;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Policies;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Users;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Diaspora.SharedKernel.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Diaspora.Application.Identity.Commands.Authentication.Login;

/// <summary>
/// Authenticates a member.
/// <para>
/// The ordering here is a security decision. The password is verified <em>before</em> the
/// account's state is inspected, so a caller who does not know the password learns
/// nothing beyond "invalid credentials" — not whether the number is registered, not
/// whether the account is locked, suspended or merely unverified. Only once the password
/// proves the caller owns the account do state-specific errors become visible, which is
/// what makes those messages helpful rather than a probing tool.
/// </para>
/// <para>
/// <b>The one thing checked before the password is a pause after wrong passwords</b> (7 Dec 2026).
/// Checked after, it was an oracle: during a lockout a wrong password answered 401 and the right
/// one 429, so whoever was guessing kept going and waited for the answer to change. No password
/// is checked during a pause, so the right one and a wrong one get the same
/// <see cref="UserErrors.SignInPaused"/>.
/// </para>
/// <para>
/// <b>It counts down like a phone</b> (8 Dec 2026). A wrong password answers
/// <see cref="UserErrors.WrongSignInDetails"/> with the tries left; the one that uses them up, and
/// every one after a pause ends, answers <see cref="UserErrors.SignInPaused"/> for longer each
/// time (<see cref="LockoutPolicy"/>). An address with no account counts down and pauses exactly
/// the same way (<see cref="IUnknownAddressSignInAttempts"/>), so neither the number nor the pause
/// says whether an account exists. The owner of a real account also hears privately: a wrong
/// password that starts a pause publishes <c>UserSignInPausedIntegrationEvent</c>, and a
/// security notice follows.
/// </para>
/// <para>
/// When no account matches, the request still pays for one password hash against a dummy
/// value. Sign-in has to take the same time either way; otherwise the response latency
/// itself answers "is this number registered". A pause pays for the same dummy hash, for
/// the same reason.
/// </para>
/// </summary>
public sealed class LoginCommandHandler : ICommandHandler<LoginCommand, AuthenticationResponse>
{
    private readonly IUserRepository _users;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenIssuanceService _tokenIssuance;
    private readonly IDeviceRegistrationService _deviceRegistration;
    private readonly ISecurityEventWriter _securityEvents;
    private readonly IIdentityPolicyProvider _policies;
    private readonly IRequestContext _requestContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IAvatarUrlResolver _avatars;
    private readonly IUnknownAddressSignInAttempts _unknownAddresses;
    private readonly IAccountDeletionMailer _deletionMailer;
    private readonly ILogger<LoginCommandHandler> _logger;

    public LoginCommandHandler(
        IUserRepository users,
        IPasswordHasher passwordHasher,
        ITokenIssuanceService tokenIssuance,
        IDeviceRegistrationService deviceRegistration,
        ISecurityEventWriter securityEvents,
        IIdentityPolicyProvider policies,
        IRequestContext requestContext,
        IUnitOfWork unitOfWork,
        IAvatarUrlResolver avatars,
        IUnknownAddressSignInAttempts unknownAddresses,
        IAccountDeletionMailer deletionMailer,
        IClock clock,
        ILogger<LoginCommandHandler> logger)
    {
        _users = users;
        _passwordHasher = passwordHasher;
        _tokenIssuance = tokenIssuance;
        _deviceRegistration = deviceRegistration;
        _securityEvents = securityEvents;
        _policies = policies;
        _requestContext = requestContext;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _avatars = avatars;
        _unknownAddresses = unknownAddresses;
        _deletionMailer = deletionMailer;
        _logger = logger;
    }

    public async Task<Result<AuthenticationResponse>> Handle(
        LoginCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = _clock.UtcNow;
        var lockout = _policies.Current.Lockout;

        // ── Sign-in is by email address now, not by phone number ──────────────────
        //
        // The one-time code path charged for an SMS on every sign-in. A password costs
        // nothing to deliver, so SMS is now spent only on phone verification — the one
        // thing a message actually proves.
        //
        // Both refusals below still hash a dummy and count down exactly as a wrong password
        // does, so "no such address" and "wrong password" remain indistinguishable in timing,
        // in response and in the number of tries left. An enumerable sign-in is worse than an
        // expensive one.
        if (!EmailAddress.TryCreate(request.Email, out var email) || email is null)
        {
            _passwordHasher.Verify(_passwordHasher.DummyHash, request.Password);
            await RecordFailureAsync(null, "Malformed email address.", cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return RefuseUnknownAddress(request.Email, now, lockout);
        }

        var user = await _users.GetByEmailAsync(email, cancellationToken);
        if (user is null)
        {
            _passwordHasher.Verify(_passwordHasher.DummyHash, request.Password);
            await RecordFailureAsync(null, "No account for the supplied email address.", cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return RefuseUnknownAddress(email.Value, now, lockout);
        }

        // ── A pause is checked before the password, and says nothing about it ──────
        //
        // No password is checked while signing in is paused, right or wrong, so no answer can
        // say which it was; the dummy hash keeps the time the same as a real check. Nothing is
        // recorded against the count either: a pause is not extended by what is tried during it.
        if (user.Security.IsLockedOut(now))
        {
            _passwordHasher.Verify(_passwordHasher.DummyHash, request.Password);

            await _securityEvents.WriteAsync(new SecurityEventDraft
            {
                UserId = user.Id,
                Type = SecurityEventType.LoginBlocked,
                Severity = SecurityEventSeverity.Notice,
                Description = "Refused without checking the password: signing in is paused after repeated wrong passwords."
            }, cancellationToken);

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Refusal(user.Security, now, lockout);
        }

        var verification = _passwordHasher.Verify(user.PasswordHash, request.Password);
        if (verification == PasswordVerificationOutcome.Failed)
        {
            user.RecordFailedLogin(now, lockout);
            _users.Update(user);

            await RecordFailureAsync(user.Id, "Incorrect password.", cancellationToken);

            if (user.Security.IsLockedOut(now))
            {
                var minutes = (int)Math.Ceiling(user.Security.PauseRemaining(now).TotalMinutes);

                await _securityEvents.WriteAsync(new SecurityEventDraft
                {
                    UserId = user.Id,
                    Type = SecurityEventType.TemporaryLockoutTriggered,
                    Severity = SecurityEventSeverity.Warning,
                    Description = $"Signing in paused for {minutes} min after {user.Security.FailedLoginAttempts} wrong passwords in a row."
                }, cancellationToken);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Refusal(user.Security, now, lockout);
        }

        // The caller has proved they hold the password; specific refusals are safe now.
        var canAuthenticate = user.EnsureCanAuthenticate();

        // Signing in is how a member keeps an account they asked to delete (21 Dec 2026), and only
        // when the waiting deletion is all that stands in the way: an account that is also closed or
        // locked is refused below for that, and its deletion goes ahead.
        DateTimeOffset? cancelledDeletion = null;
        if (canAuthenticate.IsFailure && canAuthenticate.Error == UserErrors.AccountDeletionScheduled)
        {
            cancelledDeletion = await CancelDeletionAsync(user, cancellationToken);
            canAuthenticate = user.EnsureCanAuthenticate();
        }

        if (canAuthenticate.IsFailure)
        {
            await _securityEvents.WriteAsync(new SecurityEventDraft
            {
                UserId = user.Id,
                Type = SecurityEventType.LoginBlocked,
                Severity = SecurityEventSeverity.Notice,
                Description = canAuthenticate.Error.Code,
                Metadata = new Dictionary<string, string> { ["accessState"] = user.AccessState.Name }
            }, cancellationToken);

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // An account whose first code was never sent is still RegistrationStarted
            // (16 Dec 2026). "Cannot sign in in its current state" left it with nowhere to
            // go: registering again is refused because the account exists. Naming the
            // unfinished step lets the client send the member to confirm their phone.
            return Result.Failure<AuthenticationResponse>(
                user.AccessState == AccessState.RegistrationStarted
                    ? UserErrors.PhoneNotConfirmed
                    : canAuthenticate.Error);
        }

        if (verification == PasswordVerificationOutcome.SucceededNeedsRehash)
        {
            // The plaintext is in hand exactly once per sign-in; this is the only moment
            // an older hash can be upgraded without asking the member to do anything.
            user.UpgradePasswordHash(_passwordHasher.Hash(request.Password));
            _logger.LogInformation("Upgraded the stored password hash for user {UserId}.", user.Id);
        }

        var platform = IdentityValueParser.ParsePlatform(request.Platform);

        var deviceId = await _deviceRegistration.ResolveAsync(
            user, request.DeviceIdentifier, request.DeviceName, platform, request.AppVersion, cancellationToken);

        var issuance = await _tokenIssuance.IssueForNewSessionAsync(
            user,
            new SessionCreationContext
            {
                DeviceId = deviceId,
                DeviceIdentifier = request.DeviceIdentifier,
                DeviceName = request.DeviceName,
                Platform = platform,
                AppVersion = request.AppVersion,
                IpAddress = _requestContext.IpAddress,
                UserAgent = _requestContext.UserAgent
            },
            cancellationToken);

        if (issuance.IsFailure)
        {
            return Result.Failure<AuthenticationResponse>(issuance.Error);
        }

        var outcome = issuance.Value;

        user.RecordSuccessfulLogin(outcome.Session.Id, now);
        _users.Update(user);

        await _securityEvents.WriteAsync(new SecurityEventDraft
        {
            UserId = user.Id,
            SessionId = outcome.Session.Id,
            Type = SecurityEventType.LoginSucceeded,
            Severity = SecurityEventSeverity.Informational,
            Description = $"Signed in from {outcome.Session.DeviceName}."
        }, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (cancelledDeletion is not null)
        {
            await AccountDeletionCancellation.NoticeAsync(user, _deletionMailer, _logger, cancellationToken);
        }

        return Result.Success(TokenMapper.ToAuthenticationResponse(outcome, user, _avatars, cancelledDeletion));
    }

    /// <summary>
    /// Clears the waiting deletion and records it. Saved with the sign-in, so a sign-in that fails
    /// after this point cancels nothing.
    /// </summary>
    private async Task<DateTimeOffset?> CancelDeletionAsync(User user, CancellationToken cancellationToken)
    {
        var scheduledFor = user.DeletionScheduledFor;

        if (user.CancelDeletion().IsFailure)
        {
            return null;
        }

        _users.Update(user);

        await _securityEvents.WriteAsync(
            AccountDeletionCancellation.Event(user, scheduledFor, "Signed in with the password"),
            cancellationToken);

        return scheduledFor;
    }

    /// <summary>
    /// What a refused sign-in answers, from the state it left: the tries left, or the pause.
    /// </summary>
    private static Result<AuthenticationResponse> Refusal(
        UserSecurityProfile security, DateTimeOffset now, LockoutPolicy lockout) =>
        Result.Failure<AuthenticationResponse>(security.IsLockedOut(now)
            ? UserErrors.SignInPaused(security.PauseRemaining(now))
            : UserErrors.WrongSignInDetails(security.AttemptsRemaining(now, lockout)));

    /// <summary>
    /// An address with no account counts down and pauses exactly as a wrong password would, so
    /// the answer cannot say which it was. During its pause nothing is recorded, as for an account.
    /// </summary>
    private Result<AuthenticationResponse> RefuseUnknownAddress(
        string address, DateTimeOffset now, LockoutPolicy lockout)
    {
        var security = _unknownAddresses.Current(address, now);

        if (!security.IsLockedOut(now))
        {
            security = _unknownAddresses.RecordFailure(address, now, lockout);
        }

        return Refusal(security, now, lockout);
    }

    private Task RecordFailureAsync(
        SharedKernel.Identity.UserId? userId,
        string description,
        CancellationToken cancellationToken) =>
        _securityEvents.WriteAsync(new SecurityEventDraft
        {
            UserId = userId,
            Type = SecurityEventType.LoginFailed,
            Severity = SecurityEventSeverity.Warning,
            Description = description
        }, cancellationToken);
}
