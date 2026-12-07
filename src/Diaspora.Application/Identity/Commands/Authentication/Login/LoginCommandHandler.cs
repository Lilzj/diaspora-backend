using Diaspora.Application.Abstractions;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Mapping;
using Diaspora.Application.Identity.Models;
using Diaspora.Application.Identity.Validation;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Errors;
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
/// <b>The one thing checked before the password is a failed-login lockout</b> (7 Dec 2026), and
/// it answers exactly as a wrong password does. Checked after, it was an oracle: during a lockout
/// a wrong password answered 401 and the right one 429, so whoever was guessing kept going and
/// waited for the answer to change. Now no password is checked during a lockout and every
/// refusal is <see cref="UserErrors.SignInRefused"/>, which states the lockout rule rather than
/// whether it applied. The owner hears the specifics privately: the wrong password that starts a
/// lockout publishes <c>UserSignInPausedIntegrationEvent</c>, and a security notice follows.
/// </para>
/// <para>
/// When no account matches, the request still pays for one password hash against a dummy
/// value. Sign-in has to take the same time either way; otherwise the response latency
/// itself answers "is this number registered". A lockout pays for the same dummy hash, for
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
        _logger = logger;
    }

    public async Task<Result<AuthenticationResponse>> Handle(
        LoginCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = _clock.UtcNow;
        var lockout = _policies.Current.Lockout;

        // Every refusal below is this one error, and it is worded from the policy.
        var refused = UserErrors.SignInRefused(lockout);

        // ── Sign-in is by email address now, not by phone number ──────────────────
        //
        // The one-time code path charged for an SMS on every sign-in. A password costs
        // nothing to deliver, so SMS is now spent only on phone verification — the one
        // thing a message actually proves.
        //
        // Both refusals below still hash a dummy and return the same generic error, so
        // "no such address" and "wrong password" remain indistinguishable in both
        // timing and response. An enumerable sign-in is worse than an expensive one.
        if (!EmailAddress.TryCreate(request.Email, out var email) || email is null)
        {
            _passwordHasher.Verify(_passwordHasher.DummyHash, request.Password);
            await RecordFailureAsync(null, "Malformed email address.", cancellationToken);
            return Result.Failure<AuthenticationResponse>(refused);
        }

        var user = await _users.GetByEmailAsync(email, cancellationToken);
        if (user is null)
        {
            _passwordHasher.Verify(_passwordHasher.DummyHash, request.Password);
            await RecordFailureAsync(null, "No account for the supplied email address.", cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure<AuthenticationResponse>(refused);
        }

        // ── A lockout is checked before the password, and answers like a wrong one ──
        //
        // No password is checked while signing in is paused, right or wrong, so no answer can
        // say which it was; the dummy hash keeps the time the same as a real check. Nothing is
        // recorded against the count either: a lockout is not extended by what is tried during it.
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
            return Result.Failure<AuthenticationResponse>(refused);
        }

        var verification = _passwordHasher.Verify(user.PasswordHash, request.Password);
        if (verification == PasswordVerificationOutcome.Failed)
        {
            user.RecordFailedLogin(now, lockout);
            _users.Update(user);

            await RecordFailureAsync(user.Id, "Incorrect password.", cancellationToken);

            if (user.Security.IsLockedOut(now))
            {
                await _securityEvents.WriteAsync(new SecurityEventDraft
                {
                    UserId = user.Id,
                    Type = SecurityEventType.TemporaryLockoutTriggered,
                    Severity = SecurityEventSeverity.Warning,
                    Description = $"Temporary lockout after {user.Security.FailedLoginAttempts} failed attempts."
                }, cancellationToken);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure<AuthenticationResponse>(refused);
        }

        // The caller has proved they hold the password; specific refusals are safe now.
        var canAuthenticate = user.EnsureCanAuthenticate();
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
            return Result.Failure<AuthenticationResponse>(canAuthenticate.Error);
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

        return Result.Success(TokenMapper.ToAuthenticationResponse(outcome, user, _avatars));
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
