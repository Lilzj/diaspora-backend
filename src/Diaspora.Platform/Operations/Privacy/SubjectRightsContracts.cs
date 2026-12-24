namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// A member's export, assembled across every module that can contribute one.
/// </summary>
/// <param name="UserId">Who it is about.</param>
/// <param name="GeneratedAt">When it was assembled. An export is a snapshot and says so.</param>
/// <param name="Sections">What each module contributed.</param>
/// <param name="ModulesWithoutExportProvider">
/// The modules that hold data and have no <see cref="IDataExportProvider"/>.
/// <para>
/// <b>Carried in the export itself rather than left out of it.</b> An export that silently omitted
/// half the platform would be worse than no export: the member would reasonably read it as "this is
/// everything Diaspora holds about me". This names the modules whose contribution is missing, so the
/// document is honest about its own completeness.
/// </para>
/// </param>
public sealed record PersonalDataExport(
    Guid UserId,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<ExportSection> Sections,
    IReadOnlyList<string> ModulesWithoutExportProvider);

/// <summary>
/// What an erasure did, or would do.
/// </summary>
/// <param name="UserId">Who.</param>
/// <param name="CompletedAt">When. Null on a preview, which changes nothing.</param>
/// <param name="IsPreview">Whether anything actually happened.</param>
/// <param name="Results">What each module reported.</param>
/// <param name="ModulesWithoutErasureProvider">
/// The modules with no <see cref="IDataErasureProvider"/> — that is, the ones that could not be asked.
/// Named for the same reason the export names its gaps: a receipt that listed only what was erased
/// would read as a complete one.
/// </param>
/// <param name="Failures">
/// Modules whose erasure threw. Recorded rather than swallowed, because a partial erasure that
/// reported success is the worst outcome available here.
/// </param>
public sealed record AccountErasureReceipt(
    Guid UserId,
    DateTimeOffset? CompletedAt,
    bool IsPreview,
    IReadOnlyList<ErasureResult> Results,
    IReadOnlyList<string> ModulesWithoutErasureProvider,
    IReadOnlyList<string> Failures)
{
    /// <summary>Whether every module that could be asked answered without throwing.</summary>
    public bool IsComplete => Failures.Count == 0;
}

/// <summary>
/// Assembles a member's data from every module that can produce it.
/// </summary>
public interface IPersonalDataExportService
{
    Task<PersonalDataExport> ExportAsync(Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs an erasure across every module that can perform one.
/// <para>
/// <b>Ordering is deliberate and Identity goes last.</b> Every other provider needs to be able to find
/// the member while it works; anonymising the identity first would leave the modules that came after
/// it erasing on behalf of somebody the platform can no longer name.
/// </para>
/// <para>
/// <b>One module's failure does not abandon the rest.</b> The alternative — stop at the first
/// exception — leaves a member half-erased with no record of where it stopped. Each module is asked,
/// each answer is recorded, and the receipt says which ones threw so the request can be finished
/// rather than guessed at.
/// </para>
/// </summary>
public interface IAccountErasureService
{
    /// <summary>What would happen. Changes nothing.</summary>
    Task<AccountErasureReceipt> PreviewAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Performs the erasure. Irreversible.</summary>
    Task<AccountErasureReceipt> EraseAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Goes through an account that was erased before, for what was kept until something ended (23 Dec 2026).
    /// <para>
    /// <b>The same erasure, asked again, and not a second kind of delete.</b> Each module still decides about its own
    /// tables, in the one place where it always did. It hears from <see cref="IErasureReviews"/> which of the things it
    /// held back still have to wait, and from <see cref="IErasureContext"/> whether the period for complaints is over.
    /// Whatever was erased the first time is gone, so there is nothing to do twice.
    /// </para>
    /// <para>
    /// The answer says in <see cref="ErasureResult.Until"/> what is still waiting, and what for. It is not a receipt
    /// for anybody: the member has gone, and was told all of this when they left.
    /// </para>
    /// </summary>
    /// <param name="complaintsPeriodOver">Whether <see cref="IErasureRetention.Complaints"/> has passed.</param>
    Task<AccountErasureReceipt> EraseAgainAsync(
        Guid userId, bool complaintsPeriodOver, CancellationToken cancellationToken = default);
}

/// <summary>
/// Asks every module what the member must settle before their account can be deleted (21 Dec 2026).
/// <para>
/// <b>Fails closed.</b> A module that cannot answer is reported as
/// <see cref="AccountDeletionBlockerKind.CheckUnavailable"/> rather than left out, because leaving it
/// out would read as "nothing to settle" and let an account holding money be erased.
/// </para>
/// </summary>
public interface IAccountDeletionBlockerService
{
    Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// What deleting the account would do, how long the wait is, and what must be settled first
/// (21 Dec 2026).
/// <para>
/// <b>Every field of <see cref="AccountErasureReceipt"/> is here under its own name</b>, at the top
/// level. The app already installed reads this route as a receipt, so the wait and the blockers are
/// added beside those fields rather than wrapping them.
/// </para>
/// </summary>
/// <param name="UserId">Who.</param>
/// <param name="CompletedAt">Always null: a preview changes nothing.</param>
/// <param name="IsPreview">Always true.</param>
/// <param name="Results">What each module would do at erasure.</param>
/// <param name="ModulesWithoutErasureProvider">The modules that could not be asked.</param>
/// <param name="Failures">Modules whose preview threw.</param>
/// <param name="CanRequest">Whether a request now would be accepted: nothing needs settling first.</param>
/// <param name="WaitDays">How long the account waits, hidden, before it is erased.</param>
/// <param name="WouldBeDeletedOn">When the account would be erased if it were requested now.</param>
/// <param name="Blockers">What must be settled first. Empty when <paramref name="CanRequest"/> is true.</param>
public sealed record AccountDeletionPreview(
    Guid UserId,
    DateTimeOffset? CompletedAt,
    bool IsPreview,
    IReadOnlyList<ErasureResult> Results,
    IReadOnlyList<string> ModulesWithoutErasureProvider,
    IReadOnlyList<string> Failures,
    bool CanRequest,
    int WaitDays,
    DateTimeOffset WouldBeDeletedOn,
    IReadOnlyList<AccountDeletionBlocker> Blockers)
{
    /// <summary>Whether every module that could be asked answered without throwing.</summary>
    public bool IsComplete => Failures.Count == 0;

    /// <summary>The receipt's fields, with the wait and the blockers beside them.</summary>
    public static AccountDeletionPreview From(
        AccountErasureReceipt receipt,
        IReadOnlyList<AccountDeletionBlocker> blockers,
        int waitDays,
        DateTimeOffset wouldBeDeletedOn)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(blockers);

        return new AccountDeletionPreview(
            receipt.UserId,
            receipt.CompletedAt,
            receipt.IsPreview,
            receipt.Results,
            receipt.ModulesWithoutErasureProvider,
            receipt.Failures,
            CanRequest: blockers.Count == 0,
            waitDays,
            wouldBeDeletedOn,
            blockers);
    }
}

/// <summary>
/// A deletion the member asked for, and when it takes effect (21 Dec 2026).
/// </summary>
/// <param name="RequestedAt">When it was asked for.</param>
/// <param name="ScheduledFor">When the account is erased, unless the member signs in before then.</param>
/// <param name="WaitDays">How long the wait is.</param>
/// <param name="Message">What to tell the member, with the date in words.</param>
public sealed record AccountDeletionSchedule(
    DateTimeOffset RequestedAt,
    DateTimeOffset ScheduledFor,
    int WaitDays,
    string Message)
{
    /// <summary>
    /// Always empty: nothing is erased when the deletion is asked for. Kept for the app already
    /// installed, whose screen after this call lists a receipt's results and failures; without the two
    /// lists it would fail to draw instead of showing an empty receipt.
    /// </summary>
    public IReadOnlyList<ErasureResult> Results { get; } = [];

    /// <summary>Always empty. See <see cref="Results"/>.</summary>
    public IReadOnlyList<string> Failures { get; } = [];
}
