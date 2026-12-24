using System.Collections.Concurrent;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Operations.Privacy;
using Diaspora.Persistence.Identity;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.IntegrationTests.Common;

/// <summary>The members the erasure sweep asked to erase during a test run, in order.</summary>
public sealed class CapturedErasures
{
    private readonly ConcurrentQueue<Guid> _erased = new();

    public void Record(Guid userId) => _erased.Enqueue(userId);

    /// <summary>How many times <paramref name="userId"/> was erased. Twice would be a defect.</summary>
    public int Count(Guid userId) => _erased.Count(erased => erased == userId);
}

/// <summary>
/// The platform's erasure, for the SQLite suite (21 Dec 2026).
/// <para>
/// <b>Identity's own erasure cannot run on SQLite</b>: it draws the erased account's placeholder
/// number from a PostgreSQL sequence. So this records whom it was asked to erase and does to the
/// account what that provider does — a placeholder number from a range of its own, the tombstone name,
/// the account closed — and everything after the erasure runs as it would: the save, the last email,
/// a sign-in that no longer works. The preview is the platform's own. A host on PostgreSQL keeps the
/// real erasure throughout.
/// </para>
/// <para>
/// It switches the scope's erasure on, as the platform's does (21 Dec 2026), so the save after it stamps
/// nobody and the member counts as erased to anything that asks.
/// </para>
/// </summary>
public sealed class RecordingAccountErasureService : IAccountErasureService
{
    /// <summary>Where this suite's placeholder numbers start: far above anything a sequence reaches here.</summary>
    private static long _placeholders = 77_000_000_000;

    private readonly AccountErasureService _platform;
    private readonly IUserRepository _users;
    private readonly IErasureContext _erasure;
    private readonly CapturedErasures _captured;

    public RecordingAccountErasureService(
        AccountErasureService platform, IUserRepository users, IErasureContext erasure, CapturedErasures captured)
    {
        _platform = platform;
        _users = users;
        _erasure = erasure;
        _captured = captured;
    }

    public Task<AccountErasureReceipt> PreviewAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _platform.PreviewAsync(userId, cancellationToken);

    /// <summary>
    /// The platform's own (23 Dec 2026). Identity has nothing to draw a number for any more: the account has its
    /// placeholder.
    /// </summary>
    public Task<AccountErasureReceipt> EraseAgainAsync(
        Guid userId, bool complaintsPeriodOver, CancellationToken cancellationToken = default) =>
        _platform.EraseAgainAsync(userId, complaintsPeriodOver, cancellationToken);

    public async Task<AccountErasureReceipt> EraseAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        _captured.Record(userId);
        _erasure.Begin(userId);

        // The tracked account the sweep loaded, as Identity's provider finds it.
        var user = await _users.GetByIdAsync(UserId.From(userId), cancellationToken);

        var anonymized = user?.Anonymize(
            IdentityPrivacy.TombstoneNumber(Interlocked.Increment(ref _placeholders)),
            IdentityPrivacy.TombstoneName(),
            DateTimeOffset.UtcNow);

        return new AccountErasureReceipt(
            userId,
            DateTimeOffset.UtcNow,
            IsPreview: false,
            [new ErasureResult(IdentityPrivacy.Module, "account", ErasureOutcome.Anonymized, user is null ? 0 : 1)],
            ModulesWithoutErasureProvider: [],
            Failures: anonymized is { IsFailure: true } ? [IdentityPrivacy.Module] : []);
    }
}
