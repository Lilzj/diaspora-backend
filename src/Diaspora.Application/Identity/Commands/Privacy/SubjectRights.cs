using System.Globalization;
using Diaspora.Application.Abstractions;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Models;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Sessions;
using Diaspora.Domain.Identity.Users;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Application.Identity.Commands.Privacy;

/// <summary>Everything the platform holds that the member gave it.</summary>
// PrivacyController is [Authorize] at the class, and the export is of the caller's own data,
// scoped from the token.
[RequireAuthentication(
    "The caller's own data, scoped from the token. A permission here would gate a member out of " +
    "their own export.")]
public sealed record ExportMyDataQuery : IQuery<PersonalDataExport>;

/// <summary>What deleting this account would do, and what must be settled first. Changes nothing.</summary>
// Same gate and same scoping as DeleteMyAccountCommand.
[RequireAuthentication("What erasing the caller's own account would do. Reads nothing but their own data.")]
public sealed record PreviewMyAccountDeletionQuery : IQuery<AccountDeletionPreview>;

/// <summary>
/// Asks for the caller's account to be deleted. It is hidden and signed out at once, and erased when
/// the wait ends; signing in before then cancels it (owner's decision, 21 Dec 2026).
/// </summary>
/// <param name="CurrentPassword">
/// Re-authentication, and not ceremony. The request ends in an erasure nothing can undo, and a bearer
/// token left on an unlocked phone is enough to make it. Asking for the password means the person
/// pressing the button is the person who owns the account, which is a question a valid token cannot
/// answer on its own.
/// </param>
/// <param name="Confirmation">
/// The member must type the confirmation phrase. Belt and braces on a destructive action, and it is
/// what stops a mis-tapped button from ending an account.
/// </param>
// PrivacyController is [Authorize] at the class. The caller may only ever delete themselves,
// which the handler enforces from the token rather than from the request.
[RequireAuthentication(
    "Erasing the caller's own account. The identity comes from the token, so there is nobody else " +
    "it could erase.")]
public sealed record DeleteMyAccountCommand(
    string CurrentPassword,
    string Confirmation) : ICommand<AccountDeletionSchedule>;

/// <summary>The refusals a deletion request can meet, besides the password's.</summary>
public static class AccountDeletionErrors
{
    /// <summary>The problem member that lists what must be settled first.</summary>
    public const string BlockersDetail = "blockers";

    public static readonly Error NotConfirmed = Error.Validation(
        "Identity.Account.DeletionNotConfirmed",
        $"Type {DeleteMyAccountCommandHandler.RequiredConfirmation} to confirm that this account should be erased.");

    /// <summary>
    /// A 409 carrying every blocker, each in words, so the app can list them without a second call.
    /// </summary>
    public static Error Blocked(IReadOnlyList<AccountDeletionBlocker> blockers) =>
        Error.Conflict(
                "Identity.Account.DeletionBlocked",
                "Some things have to be settled before this account can be deleted.")
            .WithDetail(BlockersDetail, blockers);

    public static Error TooManyAttempts(TimeSpan wait) =>
        Error.RateLimited(
                "Identity.Account.DeletionAttemptsExceeded",
                "Too many attempts. Please wait before trying again.")
            .WithRetryAfter(wait);
}

/// <summary>Assembles the caller's export.</summary>
public sealed class ExportMyDataQueryHandler
    : IQueryHandler<ExportMyDataQuery, PersonalDataExport>
{
    private readonly IPersonalDataExportService _export;
    private readonly ICurrentIdentityContext _currentIdentity;

    public ExportMyDataQueryHandler(
        IPersonalDataExportService export, ICurrentIdentityContext currentIdentity)
    {
        _export = export;
        _currentIdentity = currentIdentity;
    }

    public async Task<Result<PersonalDataExport>> Handle(
        ExportMyDataQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentIdentity.UserId;

        return userId is null
            ? Result.Failure<PersonalDataExport>(UserErrors.InvalidCredentials)
            : Result.Success(await _export.ExportAsync(userId.Value, cancellationToken));
    }
}

/// <summary>
/// Shows the member what deletion would do before they ask for it: what each module would erase, how
/// long the wait is, and what must be settled first. Asking for it with a blocker outstanding is
/// refused with the same list.
/// </summary>
public sealed class PreviewMyAccountDeletionQueryHandler
    : IQueryHandler<PreviewMyAccountDeletionQuery, AccountDeletionPreview>
{
    private readonly IAccountErasureService _erasure;
    private readonly IAccountDeletionBlockerService _blockers;
    private readonly IIdentityPolicyProvider _policies;
    private readonly ICurrentIdentityContext _currentIdentity;
    private readonly IClock _clock;

    public PreviewMyAccountDeletionQueryHandler(
        IAccountErasureService erasure,
        IAccountDeletionBlockerService blockers,
        IIdentityPolicyProvider policies,
        ICurrentIdentityContext currentIdentity,
        IClock clock)
    {
        _erasure = erasure;
        _blockers = blockers;
        _policies = policies;
        _currentIdentity = currentIdentity;
        _clock = clock;
    }

    public async Task<Result<AccountDeletionPreview>> Handle(
        PreviewMyAccountDeletionQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentIdentity.UserId;
        if (userId is null)
        {
            return Result.Failure<AccountDeletionPreview>(UserErrors.InvalidCredentials);
        }

        var receipt = await _erasure.PreviewAsync(userId.Value, cancellationToken);
        var blockers = await _blockers.FindAsync(userId.Value, cancellationToken);
        var wait = _policies.Current.AccountDeletionWait;

        return Result.Success(AccountDeletionPreview.From(
            receipt, blockers, AccountDeletionWords.Days(wait), _clock.UtcNow.Add(wait)));
    }
}

/// <summary>
/// Accepts a member's request to delete their account, and starts the wait (owner's decision,
/// 21 Dec 2026).
/// <para>
/// <b>Nothing is erased here.</b> The account disappears at once — the security stamp rotates, every
/// session ends, the member's name and photo are no longer served — and the erasure sweep erases it
/// when the wait ends. Signing in before then cancels it. Until 21 Dec 2026 this handler erased the
/// account on the spot, with nothing to undo a mistake or a stolen session.
/// </para>
/// <para>
/// <b>Refused while something is unsettled</b>: money the member could still take out, or a group
/// other members belong to. The 409 lists each one, so the member is told what to do rather than that
/// they cannot. Reward points and promotional credit are forfeited and do not refuse anything.
/// </para>
/// <para>
/// <b>One save, after everything it records.</b> <c>DSP4002</c> refused two saves in the first
/// version of this handler, and for a reason that still holds: a failure between two saves leaves
/// half of the operation committed. The emails go after the save, so none announces a request that
/// was not stored.
/// </para>
/// </summary>
public sealed class DeleteMyAccountCommandHandler
    : ICommandHandler<DeleteMyAccountCommand, AccountDeletionSchedule>
{
    /// <summary>What the member has to type. Compared case-insensitively; nothing else is accepted.</summary>
    public const string RequiredConfirmation = "DELETE";

    /// <summary>
    /// Password attempts per member, as the email and phone changes allow. The route checks a
    /// password, so it is a way to guess one from a stolen session. Spent before the password is read,
    /// so a wrong guess costs the same as a right one.
    /// </summary>
    public const int AttemptLimit = 5;

    public static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(15);

    private readonly IUserRepository _users;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IAccountDeletionBlockerService _blockers;
    private readonly ISessionRevocationService _revocation;
    private readonly IAccountDeletionMailer _mailer;
    private readonly ISubjectRateLimiter _limiter;
    private readonly ICurrentIdentityContext _currentIdentity;
    private readonly ISecurityEventWriter _securityEvents;
    private readonly IIdentityPolicyProvider _policies;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ILogger<DeleteMyAccountCommandHandler> _logger;

    public DeleteMyAccountCommandHandler(
        IUserRepository users,
        IPasswordHasher passwordHasher,
        IAccountDeletionBlockerService blockers,
        ISessionRevocationService revocation,
        IAccountDeletionMailer mailer,
        ISubjectRateLimiter limiter,
        ICurrentIdentityContext currentIdentity,
        ISecurityEventWriter securityEvents,
        IIdentityPolicyProvider policies,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<DeleteMyAccountCommandHandler> logger)
    {
        _users = users;
        _passwordHasher = passwordHasher;
        _blockers = blockers;
        _revocation = revocation;
        _mailer = mailer;
        _limiter = limiter;
        _currentIdentity = currentIdentity;
        _securityEvents = securityEvents;
        _policies = policies;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>The limiter's key for one member's attempts.</summary>
    public static string AttemptKey(Guid userId) => $"account-deletion-attempts:{userId:N}";

    public async Task<Result<AccountDeletionSchedule>> Handle(
        DeleteMyAccountCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var userId = _currentIdentity.UserId;
        if (userId is null)
        {
            return Result.Failure<AccountDeletionSchedule>(UserErrors.InvalidCredentials);
        }

        if (!string.Equals(request.Confirmation?.Trim(), RequiredConfirmation, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<AccountDeletionSchedule>(AccountDeletionErrors.NotConfirmed);
        }

        var user = await _users.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<AccountDeletionSchedule>(UserErrors.NotFound);
        }

        var attempts = await _limiter.AcquireAsync(
            AttemptKey(userId.Value), AttemptLimit, AttemptWindow, cancellationToken);
        if (!attempts.IsAllowed)
        {
            return Result.Failure<AccountDeletionSchedule>(AccountDeletionErrors.TooManyAttempts(attempts.RetryAfter));
        }

        // The same coarse refusal the sign-in paths use. A wrong password here must not distinguish
        // itself from any other credential failure.
        if (_passwordHasher.Verify(user.PasswordHash, request.CurrentPassword ?? string.Empty)
            == PasswordVerificationOutcome.Failed)
        {
            await _securityEvents.WriteAsync(new SecurityEventDraft
            {
                UserId = userId,
                SessionId = _currentIdentity.SessionId,
                // The nearest existing type. There is no "suspicious activity" member on this enum
                // and inventing one for a single call site would put a value in a catalogue every
                // other consumer already switches on.
                Type = SecurityEventType.LoginFailed,
                Severity = SecurityEventSeverity.Warning,
                Description = "An account deletion was attempted with an incorrect password.",
            }, cancellationToken);

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result.Failure<AccountDeletionSchedule>(UserErrors.InvalidCredentials);
        }

        // After the password, so only the account's owner learns what the account holds.
        var blockers = await _blockers.FindAsync(userId.Value, cancellationToken);
        if (blockers.Count > 0)
        {
            return Result.Failure<AccountDeletionSchedule>(AccountDeletionErrors.Blocked(blockers));
        }

        var now = _clock.UtcNow;
        var wait = _policies.Current.AccountDeletionWait;

        var scheduled = user.ScheduleDeletion(now, wait);
        if (scheduled.IsFailure)
        {
            return Result.Failure<AccountDeletionSchedule>(scheduled.Error);
        }

        _users.Update(user);

        // Every session, the one that asked included: the account is gone from the member's point of
        // view as soon as the request is accepted, and signing in again is how they take it back.
        var revoked = await _revocation.RevokeAllAsync(
            user.Id, SessionRevocationReason.AccountDeletionRequested, now, cancellationToken);

        var scheduledFor = user.DeletionScheduledFor!.Value;

        await _securityEvents.WriteAsync(new SecurityEventDraft
        {
            UserId = userId,
            SessionId = _currentIdentity.SessionId,
            Type = SecurityEventType.AccountDeletionRequested,
            Severity = SecurityEventSeverity.Warning,
            Description =
                $"The member asked for the account to be deleted. It is hidden until {AccountDeletionWords.Day(scheduledFor)}, "
                + $"then erased unless they sign in first; {revoked} session(s) revoked.",
            Metadata = new Dictionary<string, string>
            {
                ["scheduledFor"] = scheduledFor.ToString("O", CultureInfo.InvariantCulture)
            }
        }, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await NoticeAsync(user, scheduledFor, cancellationToken);

        return Result.Success(new AccountDeletionSchedule(
            now, scheduledFor, AccountDeletionWords.Days(wait), AccountDeletionWords.Scheduled(scheduledFor)));
    }

    /// <summary>
    /// Only to an address the member has proved is theirs; an account with none is not emailed. A
    /// notice that fails to send changes nothing: the request is already stored.
    /// </summary>
    private async Task NoticeAsync(User user, DateTimeOffset scheduledFor, CancellationToken cancellationToken)
    {
        if (!user.IsEmailVerified || !_mailer.IsConfigured)
        {
            return;
        }

        var noticed = await _mailer.SendNoticeAsync(new AccountDeletionNotice
        {
            Address = user.Email!.Value,
            Stage = AccountDeletionNoticeStage.Requested,
            DeletesOn = scheduledFor,
            Language = user.PreferredLanguage.Value
        }, cancellationToken);

        if (!noticed)
        {
            _logger.LogWarning("The deletion notice to the email address of {UserId} was not accepted.", user.Id.Value);
        }
    }
}
