using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Diaspora.Infrastructure.Identity.Hosting;

/// <summary>What one pass did about accounts that were erased before.</summary>
/// <param name="Finished">Accounts gone through with nothing left to wait for.</param>
/// <param name="Waiting">Accounts where something is still being looked at. They are gone through again tomorrow.</param>
/// <param name="Failed">Accounts where something went wrong. The next pass tries them again.</param>
public sealed record ErasureFollowUpResult(int Finished, int Waiting, int Failed)
{
    public static readonly ErasureFollowUpResult Nothing = new(0, 0, 0);
}

/// <summary>
/// Goes through erased accounts again when the time of something they left is up (23 Dec 2026).
/// <para>
/// A member who deletes their account is told that some things stay for a while: until a review ends, or for twelve
/// months. This is what makes the end of those sentences true. It runs at the end of every pass of
/// <see cref="AccountErasureSweep"/>, inside the same lease, because it is the same work and needs no loop of its own.
/// </para>
/// <para>
/// <b>It asks for the same erasure once more</b> (<see cref="IAccountErasureService.EraseAgainAsync"/>) and does nothing
/// else. No email, because there is no address any more, and no second note in the security log that the account was
/// erased, because it was erased once.
/// </para>
/// <para>
/// <b>An account whose review goes on is asked about again the next day</b>, for as long as that takes, also when the
/// twelve months are over in the meantime: a case that is open is not something a date can close.
/// </para>
/// <para>
/// <b>When nothing is due it asks one small question of a small table</b>, and once a day it clears away the addresses
/// and numbers that may be used again.
/// </para>
/// </summary>
public sealed class ErasureFollowUpPass
{
    /// <summary>Accounts per pass, as for the deletions before it. The next pass is an hour away.</summary>
    private const int BatchSize = 50;

    /// <summary>How long after a review was found to be going on it is asked about again.</summary>
    private static readonly TimeSpan BetweenQuestions = TimeSpan.FromDays(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger _logger;

    private DateOnly _bansClearedOn;

    public ErasureFollowUpPass(IServiceScopeFactory scopes, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(logger);

        _scopes = scopes;
        _logger = logger;
    }

    private enum Outcome
    {
        Finished,
        Waiting,
        Failed
    }

    /// <summary>
    /// What an erasure leaves to come back for, to be saved with it.
    /// <para>
    /// The one for the twelve months always, whether anything was kept or not. The one for a review when something is
    /// waiting for one, and also when a module could not do its part: until now that was left for somebody to finish by
    /// hand, and it is the same question asked again.
    /// </para>
    /// </summary>
    public static IEnumerable<ErasureFollowUp> For(
        UserId userId, AccountErasureReceipt receipt, DateTimeOffset now, TimeSpan complaints)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        if (IsWaiting(receipt) || receipt.Failures.Count > 0)
        {
            yield return ErasureFollowUp.For(userId, ErasureFollowUpKind.Review, now.Add(BetweenQuestions));
        }

        yield return ErasureFollowUp.For(userId, ErasureFollowUpKind.Complaints, now.Add(complaints));
    }

    /// <summary>One batch. It never throws, so what the pass did before it is still told.</summary>
    public async Task<ErasureFollowUpResult> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await GoThroughAllAsync(await ListDueAsync(cancellationToken), cancellationToken);

            await ClearEndedBansAsync(cancellationToken);

            return result;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(
                exception, "Could not look for erased accounts whose time is up. The next pass looks again.");

            return ErasureFollowUpResult.Nothing;
        }
    }

    private async Task<IReadOnlyList<ErasureFollowUp>> ListDueAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IErasureFollowUps>().ListDueAsync(
            scope.ServiceProvider.GetRequiredService<IClock>().UtcNow, BatchSize, cancellationToken);
    }

    private async Task<ErasureFollowUpResult> GoThroughAllAsync(
        IReadOnlyList<ErasureFollowUp> due, CancellationToken cancellationToken)
    {
        if (due.Count == 0)
        {
            return ErasureFollowUpResult.Nothing;
        }

        var finished = 0;
        var waiting = 0;
        var failed = 0;

        foreach (var account in due.GroupBy(followUp => followUp.UserId))
        {
            Outcome outcome;

            try
            {
                outcome = await GoThroughAsync(
                    account.Key,
                    complaintsPeriodOver: account.Any(followUp => followUp.Kind == ErasureFollowUpKind.Complaints),
                    cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // One account's failure does not stop the others. It is still due, so the next pass finds it again.
                _logger.LogError(exception, "Could not go through erased member {UserId} again.", account.Key.Value);
                outcome = Outcome.Failed;
            }

            switch (outcome)
            {
                case Outcome.Finished: finished++; break;
                case Outcome.Waiting: waiting++; break;
                case Outcome.Failed: failed++; break;
            }
        }

        _logger.LogInformation(
            "Erased accounts gone through again: {Finished} finished, {Waiting} still waiting for a review, {Failed} left due after a failure.",
            finished, waiting, failed);

        return new ErasureFollowUpResult(finished, waiting, failed);
    }

    private async Task<Outcome> GoThroughAsync(
        UserId userId, bool complaintsPeriodOver, CancellationToken cancellationToken)
    {
        // A scope of its own, as for a deletion: what goes wrong for one account is not saved with the next.
        using var scope = _scopes.CreateScope();
        var services = scope.ServiceProvider;
        var now = services.GetRequiredService<IClock>().UtcNow;
        var followUps = services.GetRequiredService<IErasureFollowUps>();

        // Everything after this line deletes. A note for somebody who still has an account can only have come from a
        // mistake, and a mistake in this table must not cost a member everything they have.
        if (!await IsErasedAsync(services, userId, cancellationToken))
        {
            _logger.LogError(
                "{UserId} is on the list of erased accounts and is not one. Nothing was deleted.", userId.Value);

            await AskAgainAsync(now.Add(BetweenQuestions));

            return Outcome.Failed;
        }

        var receipt = await services.GetRequiredService<IAccountErasureService>()
            .EraseAgainAsync(userId.Value, complaintsPeriodOver, cancellationToken);

        if (receipt.Failures.Count > 0)
        {
            _logger.LogError(
                "Went through erased member {UserId} again, but {Failures} could not erase their part. It stays due.",
                userId.Value,
                string.Join(", ", receipt.Failures));

            // Due still, and behind everybody who has waited longer: accounts that keep failing must not be the only
            // ones a pass ever gets to.
            await AskAgainAsync(now);

            return Outcome.Failed;
        }

        if (IsWaiting(receipt))
        {
            await AskAgainAsync(now.Add(BetweenQuestions));

            return Outcome.Waiting;
        }

        foreach (var followUp in await AnsweredAsync())
        {
            followUps.Remove(followUp);
        }

        // Also what a module changed and left for its caller to save.
        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);

        return Outcome.Finished;

        async Task AskAgainAsync(DateTimeOffset at)
        {
            foreach (var followUp in await AnsweredAsync())
            {
                followUp.AskAgainAt(at);
            }

            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
        }

        // Going through an account after the twelve months answers the question about its reviews as well. The other way
        // round it does not: the twelve months are still to come.
        async Task<IEnumerable<ErasureFollowUp>> AnsweredAsync() =>
            (await followUps.ListForAccountAsync(userId, cancellationToken))
            .Where(followUp => complaintsPeriodOver || followUp.Kind == ErasureFollowUpKind.Review);
    }

    private static async Task<bool> IsErasedAsync(
        IServiceProvider services, UserId userId, CancellationToken cancellationToken)
    {
        var accounts = await services.GetRequiredService<IErasedAccounts>()
            .GetByIdsIncludingErasedAsync([userId], cancellationToken);

        return accounts.Any(account => account.IsAnonymized);
    }

    private static bool IsWaiting(AccountErasureReceipt receipt) =>
        receipt.Results.Any(result => result.Until == ErasureRetentionEnd.ReviewEnds && result.RecordsAffected > 0);

    /// <summary>
    /// Deletes the codes of addresses and numbers that may be used again. Once a day is often enough, because they end
    /// on a day, and from that day on they refuse nobody whether they are still there or not.
    /// </summary>
    private async Task ClearEndedBansAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var today = BannedContact.DayOf(scope.ServiceProvider.GetRequiredService<IClock>().UtcNow);

        if (_bansClearedOn == today)
        {
            return;
        }

        var cleared = await scope.ServiceProvider.GetRequiredService<IBannedContacts>()
            .DeleteEndedAsync(today, cancellationToken);

        _bansClearedOn = today;

        if (cleared > 0)
        {
            _logger.LogInformation("{Cleared} address(es) and number(s) may be used for an account again.", cleared);
        }
    }
}
