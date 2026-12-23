using System.Globalization;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Models;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Identity.Options;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Operations.Scheduling;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Infrastructure.Identity.Hosting;

/// <summary>What one pass of <see cref="AccountErasureSweep"/> did.</summary>
/// <param name="Erased">Accounts erased.</param>
/// <param name="Postponed">Accounts whose erasure moved back, because something was still unsettled.</param>
/// <param name="Failed">Accounts left due because something went wrong. The next pass tries them again.</param>
public sealed record AccountErasurePass(int Erased, int Postponed, int Failed)
{
    public static readonly AccountErasurePass Nothing = new(0, 0, 0);

    /// <summary>What it did about accounts that were erased before.</summary>
    public ErasureFollowUpResult FollowUps { get; init; } = ErasureFollowUpResult.Nothing;
}

/// <summary>
/// Erases accounts whose deletion has come due (owner's decision, 21 Dec 2026).
/// <para>
/// <b>The wait is where a member changes their mind, so the sweep asks again at the end.</b> Each due
/// account is loaded afresh and checked again: still due, so not signed in since, and nothing left to
/// settle. An account that still holds money or owns a group with members in it is neither erased nor
/// dropped: its erasure moves back <see cref="IdentityModuleOptions.AccountDeletionPostponeDays"/> days,
/// it stays hidden, and the member is emailed what is left. A module that could not be asked at all is
/// not erased past either, but it is the platform's failure rather than the member's to settle, so the
/// account stays due and the next pass asks again.
/// </para>
/// <para>
/// <b>One account per scope, and no transaction around it.</b> The erasure service carries on past a
/// module that fails, because stopping would leave a member half erased with nothing saying where; a
/// transaction would undo that on PostgreSQL, which aborts the whole transaction at the first failed
/// statement. A scope per account keeps one member's failure out of the next member's save.
/// </para>
/// <para>
/// <b>Identity goes last inside the erasure, and it is what removes the person.</b> If the account was
/// not anonymised it stays due and the next pass tries again; what the other modules managed is kept,
/// since each of them can be asked twice. A module that failed is logged as an error and named on the
/// security event, and asked again the next day.
/// </para>
/// <para>
/// <b>What an erasure keeps for a while is come back for (23 Dec 2026).</b> The save that ends one also writes down
/// when to look at the account again, and every pass ends with the accounts whose day has come:
/// <see cref="ErasureFollowUpPass"/>.
/// </para>
/// </summary>
public sealed class AccountErasureSweep : BackgroundService
{
    private const string LockKey = "identity:account-erasure";

    /// <summary>
    /// Accounts per pass. Each asks every module, and the next pass is an hour away rather than a day,
    /// so a long queue drains over a few passes instead of holding one open.
    /// </summary>
    private const int BatchSize = 50;

    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<IdentityModuleOptions> _options;
    private readonly ILogger<AccountErasureSweep> _logger;
    private readonly ErasureFollowUpPass _followUps;

    public AccountErasureSweep(
        IServiceScopeFactory scopes,
        IOptions<IdentityModuleOptions> options,
        ILogger<AccountErasureSweep> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
        _followUps = new ErasureFollowUpPass(scopes, logger);
    }

    private enum Outcome
    {
        Skipped,
        Erased,
        Postponed,
        Failed
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = _options.Value;

        if (!options.EnableAccountErasureSweep)
        {
            _logger.LogInformation("AccountErasureSweep is disabled by configuration.");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.AccountErasureSweepMinutes));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunOnceAsync(stoppingToken);
        }
    }

    /// <summary>
    /// Settles one batch of due accounts, then goes through one batch of those erased before whose time is up. Public
    /// so the test suite can drive it without a timer.
    /// </summary>
    public async Task<AccountErasurePass> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _scopes.CreateScope();

            var locks = scope.ServiceProvider.GetService<IDistributedLock>();

            // A lease for slightly longer than the interval, so a pass that overruns is not overtaken by
            // the next one. It expires on its own if the process dies mid-pass.
            var lease = locks is null
                ? null
                : await locks.TryAcquireAsync(
                    LockKey,
                    TimeSpan.FromMinutes(_options.Value.AccountErasureSweepMinutes + 1),
                    cancellationToken);

            if (locks is not null && lease is null)
            {
                _logger.LogDebug("Another instance holds the account erasure lease.");
                return AccountErasurePass.Nothing;
            }

            try
            {
                var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
                var due = await scope.ServiceProvider.GetRequiredService<IDueAccountDeletions>()
                    .ListDueDeletionsAsync(now, BatchSize, cancellationToken);

                var pass = await SettleAllAsync(due, cancellationToken);

                return pass with { FollowUps = await _followUps.RunOnceAsync(cancellationToken) };
            }
            finally
            {
                if (lease is not null)
                {
                    await lease.DisposeAsync();
                }
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A failed pass must not stop the loop: the due accounts are still due next time.
            _logger.LogError(exception, "An account erasure pass failed. The loop continues.");

            return AccountErasurePass.Nothing;
        }
    }

    private async Task<AccountErasurePass> SettleAllAsync(
        IReadOnlyList<UserId> due, CancellationToken cancellationToken)
    {
        var erased = 0;
        var postponed = 0;
        var failed = 0;

        foreach (var userId in due)
        {
            Outcome outcome;

            try
            {
                outcome = await SettleAsync(userId, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // One member's failure does not stop the batch. Theirs is still due, so the next pass
                // finds them again.
                _logger.LogError(exception, "Could not settle the due deletion of {UserId}.", userId.Value);
                outcome = Outcome.Failed;
            }

            switch (outcome)
            {
                case Outcome.Erased: erased++; break;
                case Outcome.Postponed: postponed++; break;
                case Outcome.Failed: failed++; break;
            }
        }

        if (erased + postponed + failed > 0)
        {
            _logger.LogInformation(
                "Account erasure pass: {Erased} erased, {Postponed} postponed, {Failed} left due after a failure.",
                erased, postponed, failed);
        }

        return new AccountErasurePass(erased, postponed, failed);
    }

    private async Task<Outcome> SettleAsync(UserId userId, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var services = scope.ServiceProvider;

        var now = services.GetRequiredService<IClock>().UtcNow;
        var user = await services.GetRequiredService<IUserRepository>().GetByIdAsync(userId, cancellationToken);

        // Signed in, or moved back, since the list was read.
        if (user is null || !user.IsDeletionDue(now))
        {
            return Outcome.Skipped;
        }

        var blockers = await services.GetRequiredService<IAccountDeletionBlockerService>()
            .FindAsync(user.Id.Value, cancellationToken);

        var unsettled = blockers
            .Where(blocker => blocker.Kind != AccountDeletionBlockerKind.CheckUnavailable)
            .ToList();

        if (unsettled.Count > 0)
        {
            return await PostponeAsync(services, user, unsettled, now, cancellationToken);
        }

        // A module that could not be asked is not something for the member to settle. Nothing is
        // erased without its answer, and nothing is moved back a week or emailed about a failure of
        // the platform's own: the account stays due and the next pass asks again.
        if (blockers.Count > 0)
        {
            _logger.LogWarning(
                "Could not check everything {UserId} holds ({Modules}). The deletion stays due and is tried again.",
                user.Id.Value,
                string.Join(", ", blockers.Select(blocker => blocker.Module)));

            return Outcome.Failed;
        }

        return await EraseAsync(services, user, cancellationToken);
    }

    private async Task<Outcome> PostponeAsync(
        IServiceProvider services,
        User user,
        List<AccountDeletionBlocker> blockers,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var until = now.AddDays(_options.Value.AccountDeletionPostponeDays);

        var postponed = user.PostponeDeletion(until);
        if (postponed.IsFailure)
        {
            _logger.LogWarning(
                "Could not postpone the deletion of {UserId}: {Error}", user.Id.Value, postponed.Error.Code);
            return Outcome.Failed;
        }

        services.GetRequiredService<IUserRepository>().Update(user);

        await services.GetRequiredService<ISecurityEventWriter>().WriteAsync(new SecurityEventDraft
        {
            UserId = user.Id,
            Type = SecurityEventType.AccountDeletionPostponed,
            Severity = SecurityEventSeverity.Notice,
            Description =
                $"The deletion came due with {blockers.Count} thing(s) to settle first; "
                + $"it is tried again on {AccountDeletionWords.Day(until)}.",
            Metadata = new Dictionary<string, string>
            {
                ["until"] = until.ToString("O", CultureInfo.InvariantCulture),
                ["blockers"] = string.Join(", ", blockers.Select(blocker => $"{blocker.Module}:{blocker.Kind}"))
            }
        }, cancellationToken);

        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);

        if (user.IsEmailVerified)
        {
            await NoticeAsync(services, new AccountDeletionNotice
            {
                Address = user.Email!.Value,
                Stage = AccountDeletionNoticeStage.Postponed,
                DeletesOn = until,
                Outstanding = [.. blockers.Select(blocker => blocker.Description)],
                Language = user.PreferredLanguage.Value
            }, user.Id, cancellationToken);
        }

        return Outcome.Postponed;
    }

    private async Task<Outcome> EraseAsync(
        IServiceProvider services, User user, CancellationToken cancellationToken)
    {
        // Noted first: the erasure removes the address, and the last email goes to it.
        var address = user.IsEmailVerified ? user.Email!.Value : null;
        var language = user.PreferredLanguage.Value;

        var receipt = await services.GetRequiredService<IAccountErasureService>()
            .EraseAsync(user.Id.Value, cancellationToken);

        var unitOfWork = services.GetRequiredService<IUnitOfWork>();

        // Read from the account rather than from the receipt: Identity anonymises this same tracked
        // instance, and a module can report a failure after the part that matters has happened.
        if (!user.IsAnonymized)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogError(
                "Erasing {UserId} did not anonymise the account (failed: {Failures}). It stays due and is tried again.",
                user.Id.Value,
                string.Join(", ", receipt.Failures));

            return Outcome.Failed;
        }

        if (receipt.Failures.Count > 0)
        {
            _logger.LogError(
                "Erased {UserId}, but {Failures} could not erase their part. They are asked again tomorrow.",
                user.Id.Value,
                string.Join(", ", receipt.Failures));
        }

        // In the save that ends the erasure, so an account is never without a name and without a note of when to come
        // back for what it left.
        var followUps = services.GetRequiredService<IErasureFollowUps>();

        foreach (var followUp in ErasureFollowUpPass.For(
                     user.Id,
                     receipt,
                     services.GetRequiredService<IClock>().UtcNow,
                     services.GetRequiredService<IErasureRetention>().Complaints))
        {
            followUps.Add(followUp);
        }

        await services.GetRequiredService<ISecurityEventWriter>().WriteAsync(new SecurityEventDraft
        {
            UserId = user.Id,
            Type = SecurityEventType.AccountErased,
            Severity = SecurityEventSeverity.Critical,
            Description =
                $"The deletion the member asked for came due and the account was erased: "
                + $"{receipt.Results.Count} result(s), {receipt.Failures.Count} module(s) failed.",
            Metadata = new Dictionary<string, string>
            {
                ["failed"] = string.Join(", ", receipt.Failures),
                ["withoutProvider"] = string.Join(", ", receipt.ModulesWithoutErasureProvider)
            }
        }, cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        if (address is not null)
        {
            await NoticeAsync(services, new AccountDeletionNotice
            {
                Address = address,
                Stage = AccountDeletionNoticeStage.Completed,
                Language = language
            }, user.Id, cancellationToken);
        }

        return Outcome.Erased;
    }

    /// <summary>
    /// After the save, and never in its place: what was decided is stored whether or not the email
    /// leaves, so a transport that fails costs the member a notice, not a second erasure attempt.
    /// </summary>
    private async Task NoticeAsync(
        IServiceProvider services, AccountDeletionNotice notice, UserId userId, CancellationToken cancellationToken)
    {
        var mailer = services.GetRequiredService<IAccountDeletionMailer>();

        if (!mailer.IsConfigured)
        {
            return;
        }

        try
        {
            if (!await mailer.SendNoticeAsync(notice, cancellationToken))
            {
                _logger.LogWarning(
                    "The {Stage} deletion notice for {UserId} was not accepted.", notice.Stage, userId.Value);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                exception, "The {Stage} deletion notice for {UserId} could not be sent.", notice.Stage, userId.Value);
        }
    }
}
