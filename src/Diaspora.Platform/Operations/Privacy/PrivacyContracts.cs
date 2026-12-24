namespace Diaspora.Platform.Operations.Privacy;

/// <summary>What a module did with a member's data when asked to erase it.</summary>
public enum ErasureOutcome
{
    /// <summary>The rows were deleted.</summary>
    Deleted = 0,

    /// <summary>
    /// Identifying fields were replaced and the record kept.
    /// <para>
    /// The right answer far more often than deletion. A ledger entry cannot be deleted without
    /// destroying the balance derived from it, and a comment cannot be deleted without breaking the
    /// thread it belongs to — but neither needs to carry a name.
    /// </para>
    /// </summary>
    Anonymized = 1,

    /// <summary>Nothing of this member's was held.</summary>
    NothingHeld = 2,

    /// <summary>
    /// Kept, because something outside this platform's discretion requires it.
    /// <para>
    /// Financial records under a statutory retention period are the case that exists. The module says
    /// so explicitly and gives the reason, so the export handed to the member can say what was kept and
    /// why rather than quietly omitting it.
    /// </para>
    /// </summary>
    Retained = 3
}

/// <summary>
/// When something an erasure kept goes as well (23 Dec 2026).
/// <para>
/// <b>Until this, a line only said it in words.</b> "Kept for 12 months, then deleted" was read by the member and by
/// nobody else, and nothing on the platform ever deleted it. The end is on the line now, so what follows an erasure
/// acts on it (<see cref="IAccountErasureService.EraseAgainAsync"/>).
/// </para>
/// <para>
/// <b>A line without an end stays for good</b>, because it is somebody else's as well: a job that people applied for,
/// a review they wrote. Use <see cref="KeptUntil"/> for one that has an end, never the words alone.
/// </para>
/// </summary>
public enum ErasureRetentionEnd
{
    /// <summary>
    /// When nobody has to look at it any more: a moderator is done with it, or what held it up is settled. Asked about
    /// again every day until then, however long that takes.
    /// </summary>
    ReviewEnds = 0,

    /// <summary>When <see cref="IErasureRetention.Complaints"/> is over.</summary>
    ComplaintsPeriodEnds = 1,

    /// <summary>
    /// When <see cref="IErasureRetention.FinancialRecords"/> is over. <b>Nothing acts on this one yet.</b> The first of
    /// these periods ends years from now, and the line says so meanwhile.
    /// </summary>
    FinancialPeriodEnds = 2,

    /// <summary>
    /// On the day written on the record itself: the day somebody who was suspended may open an account again. Never
    /// later than the end of <see cref="ComplaintsPeriodEnds"/>.
    /// </summary>
    BanEnds = 3
}

/// <summary>
/// What one module did.
/// <para>
/// <b>The outcome serialises as its name.</b> The host does not register a global string-enum
/// converter — every one of the eight hundred and eighty-nine published operations would change
/// shape if it did — so this one property carries its own. A member's deletion receipt is read by a
/// person, and <c>"outcome": 3</c> is not something a client should have to hold a lookup table for.
/// </para>
/// </summary>
/// <param name="Module">Who.</param>
/// <param name="DataSet">What.</param>
/// <param name="Outcome">Which of the four.</param>
/// <param name="RecordsAffected">How many.</param>
/// <param name="Reason">
/// Required when the outcome is <see cref="ErasureOutcome.Retained"/>, and welcome on any other: it is
/// the one place a module can tell the member something useful about what it did ("Google did not
/// confirm the revocation; remove access from your Google account").
/// </param>
public sealed record ErasureResult(
    string Module,
    string DataSet,
    [property: System.Text.Json.Serialization.JsonConverter(
        typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    ErasureOutcome Outcome,
    int RecordsAffected,
    string? Reason = null)
{
    /// <summary>
    /// When what was kept goes too, or null when it stays for good. Set by <see cref="KeptUntil"/>.
    /// <para>
    /// For the platform, not for the member: <see cref="Reason"/> tells them the same in words, so this is left out of
    /// the JSON and the published contract is what it was.
    /// </para>
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ErasureRetentionEnd? Until { get; init; }
}

/// <summary>
/// When, inside one erasure, a provider runs (21 Dec 2026). Providers run stage by stage, and in
/// module-name order within a stage.
/// </summary>
public enum ErasureStage
{
    /// <summary>
    /// Everything a module holds about the member: their posts, listings, applications, messages. The
    /// default, and the stage every module but two belongs to.
    /// </summary>
    Content = 0,

    /// <summary>
    /// The member's stored files. After content, because a content provider erases the media of the
    /// rows it removes through <c>IMediaAttachments</c> and Media then takes what is left: the
    /// uploads nothing claimed and the member's own profile images.
    /// </summary>
    Media = 1,

    /// <summary>
    /// The account itself, last. Every other provider looks the member up while it works, and
    /// anonymising the account first would leave them erasing on behalf of somebody the platform can
    /// no longer resolve — silently, because a lookup that returns nothing is indistinguishable from a
    /// member who held nothing.
    /// </summary>
    Identity = 2
}

/// <summary>
/// Erases or anonymizes a member's data.
/// <para>
/// <b>One implementation per module, and the platform never guesses.</b> A central eraser that walked
/// the schema deleting rows containing a user id would break every foreign key on the platform and
/// destroy the ledger. Only the module that owns a table knows whether its rows should be deleted,
/// anonymized or kept, and what has to happen to the things pointing at them.
/// </para>
/// <para>
/// <b>Erasure does not reach backups</b>, and that is the honest position rather than an oversight: a
/// backup is immutable by design, and a system that could rewrite one has a worse problem than the one
/// being solved. The answer is retention — the backup ages out — which is why <c>RecoveryPolicy</c>
/// carries both a retention period and a backup retention, and why the privacy audit reads both.
/// </para>
/// <para>
/// <b>The rules every provider follows (21 Dec 2026).</b> Each is here because breaking it loses data
/// the member asked to keep, keeps data they asked to lose, or reports one as the other:
/// </para>
/// <list type="number">
/// <item>
/// <b>The caller's scope, and nothing else.</b> Inject the scoped <c>DiasporaDbContext</c> or the
/// module's repositories, which share it; never open a scope of your own, because what you change
/// there is saved by nobody. Never <c>ExecuteDelete</c>: modules may not, and a real delete goes
/// through <see cref="IErasurePurge"/>.
/// </item>
/// <item>
/// <b>Outside effects first.</b> Delete stored files (<c>IMediaAttachments.EraseAsync</c>) and revoke
/// tokens at an outside provider <em>before</em> the database save, and make both safe to repeat. A
/// row saved as gone while its file survives is a file nothing will ever look for again.
/// </item>
/// <item>
/// <b>Never leave half-staged changes behind a throw.</b> <c>AccountErasureService</c> catches a
/// provider's exception and carries on, and the caller then saves the shared context — so whatever a
/// provider staged before it threw is committed anyway. Check first and stage after; on a failure,
/// detach only the entries this provider staged. Never <c>ChangeTracker.Clear()</c>: it would also drop
/// the security event the caller staged.
/// </item>
/// <item>
/// <b>Phases are separate methods.</b> A provider may save more than once where events must go out
/// while rows still exist (an offer closed before its listing goes) or where a rollup reads the
/// database. DSP4002 refuses two saves in one block without <c>[Transactional]</c>, so each phase is
/// its own method. Never make the erasure <c>[Transactional]</c>: PostgreSQL aborts the whole
/// transaction at the first failed statement, and every provider after it would fail with it.
/// </item>
/// <item>
/// <b>A re-run finishes the job</b> and then reports <see cref="ErasureOutcome.NothingHeld"/>. The sweep
/// tries a failed erasure again, and a provider asked twice must not double anything or fail on what
/// the first run already did.
/// </item>
/// <item>
/// <b>Keep the member's id, except in a unique index.</b> A kept row keeps pointing at the account,
/// which is anonymised and is shown as "Deleted member" (<c>MemberProfile.IsErased</c>). Where the link
/// sits in a unique index — a reporter on a report — cut it with a per-row surrogate,
/// <c>UserId.From(row.Id.Value)</c>, never <c>UserId.Empty</c>: two erased members would collide.
/// </item>
/// <item>
/// <b>Always <c>IgnoreQueryFilters()</c>.</b> Rows the member "deleted" earlier are soft-deleted and
/// still hold every word they wrote.
/// </item>
/// <item>
/// <b>Say what happened.</b> <see cref="ErasureResult.Reason"/> may be set on any outcome; a retained
/// money record gives the reason <see cref="IErasureRetention"/> words, and a revocation the outside
/// provider did not confirm tells the member what to do about it.
/// </item>
/// <item>
/// <b>Something kept for a while says so with <see cref="KeptUntil"/>, and goes when it is asked for again</b>
/// (23 Dec 2026). The same erasure runs once more when the time is up. <see cref="IErasureReviews"/> then says which of
/// the things a moderator hid still have to wait, and <see cref="IErasureContext.IsComplaintsPeriodOver"/> whether
/// what a complaint could have needed can go. The module that keeps something is the one that deletes it.
/// </item>
/// </list>
/// <para>
/// The pieces those rules stand on: <see cref="IErasurePurge"/> for a real delete,
/// <c>IAuditStampScrubber</c> for the authorship stamps written before the erasure,
/// <see cref="IErasedMemberCheck"/> so nothing writes about the member afterwards, and
/// <see cref="ExportSection.Withheld"/> for the export's side of the same decisions.
/// </para>
/// </summary>
public interface IDataErasureProvider
{
    /// <summary>The owning module.</summary>
    string Module { get; }

    /// <summary>
    /// When this provider runs inside an erasure: content first, then stored files, then the account.
    /// <para>
    /// A default member, so the providers that existed before stages did keep compiling and run where
    /// they always would have. Media declares <see cref="ErasureStage.Media"/> and Identity
    /// <see cref="ErasureStage.Identity"/>; the erasure service also keeps running the provider named
    /// Identity last whatever it declares, the rule it had before this member existed.
    /// </para>
    /// </summary>
    ErasureStage Stage => ErasureStage.Content;

    /// <summary>
    /// What this module holds about a member, without changing anything.
    /// <para>
    /// Run first, so a member can be told what will happen before it does — and so the operation can be
    /// reviewed before it is irreversible.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Performs the erasure.</summary>
    Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>One module's contribution to a data export.</summary>
/// <param name="Module">Who.</param>
/// <param name="DataSet">What.</param>
/// <param name="Records">
/// The records, as flat dictionaries. Weakly typed because the export is assembled across every module
/// on the platform and a typed contract would need this assembly to know all of them.
/// </param>
/// <param name="WithheldReason">
/// Why this data set is not in the file, for a data set the platform holds about the member and does not
/// hand over — fraud-risk signals, moderators' private notes (owner's decision 7, 21 Dec 2026). Null for
/// every section that carries its records, and then left out of the JSON altogether, so each of those
/// serialises exactly as it did before the field existed. Build a withheld one with
/// <see cref="Withheld"/>.
/// </param>
public sealed record ExportSection(
    string Module,
    string DataSet,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Records,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? WithheldReason = null)
{
    /// <summary>
    /// A data set the member is told about and not given, with the reason.
    /// <para>
    /// <b>No records, and always emitted.</b> A provider adds this section whether or not it holds any
    /// such records for this member: a withheld section that appeared only when there was something to
    /// withhold would tell the member, by its presence, the very thing it withholds — that somebody
    /// flagged them. The export service also strips records from a withheld section a provider got
    /// wrong, for the same reason.
    /// </para>
    /// </summary>
    public static ExportSection Withheld(string module, string dataSet, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataSet);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        return new ExportSection(module, dataSet, [], reason);
    }
}

/// <summary>
/// Produces a member's data for export.
/// <para>
/// <b>What a member is entitled to is what they contributed, not what the platform derived.</b> A
/// module exports the posts, applications and messages a member wrote; it does not export their
/// affinity vector or their risk score, which are the platform's opinions rather than the member's
/// data. That line is drawn per module because only the module can draw it.
/// </para>
/// </summary>
public interface IDataExportProvider
{
    string Module { get; }

    Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>A consent decision.</summary>
/// <param name="UserId">Who.</param>
/// <param name="Purpose">What for — <c>analytics</c>, <c>marketing</c>, <c>personalization</c>.</param>
/// <param name="Granted">Whether it was given.</param>
/// <param name="RecordedAt">When.</param>
/// <param name="Version">
/// Which version of the notice they were shown. Without it, a consent record cannot answer the only
/// question that matters later — what were they actually agreeing to.
/// </param>
public sealed record ConsentRecord(
    Guid UserId,
    string Purpose,
    bool Granted,
    DateTimeOffset RecordedAt,
    string Version);

/// <summary>
/// Records and reads consent.
/// <para>
/// <b>A hook, as the brief specifies, and not a consent engine.</b> Nothing implements it and nothing
/// calls it. The two things a member is asked keep their own records (23 Dec 2026), each beside what it is
/// about: which Terms and which Privacy Policy they agreed to in Identity (<c>MemberAgreement</c>), and
/// whether they want news by email in Notifications (<c>NotificationPreference</c>). A purpose that fits
/// neither — analytics, personalisation — would write through this.
/// </para>
/// </summary>
public interface IConsentRecorder
{
    Task RecordAsync(ConsentRecord consent, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether consent is currently held. <b>Absence is not consent</b> — an unrecorded purpose returns
    /// false, which is the only defensible default.
    /// </summary>
    Task<bool> HasConsentAsync(Guid userId, string purpose, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConsentRecord>> HistoryAsync(
        Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>What the privacy audit found for one data set.</summary>
/// <param name="Module">Who owns it.</param>
/// <param name="DataSet">What it is.</param>
/// <param name="PolicyName">The recovery policy that governs its retention.</param>
/// <param name="RetentionPeriod">How long it is kept, or null when nothing says.</param>
/// <param name="HasErasureProvider">Whether the module can erase it on request.</param>
/// <param name="HasExportProvider">Whether the module can export it on request.</param>
/// <param name="HasRetentionSweeper">Whether anything actually enforces the retention period.</param>
/// <param name="Findings">What is missing.</param>
public sealed record PrivacyAuditEntry(
    string Module,
    string DataSet,
    string? PolicyName,
    TimeSpan? RetentionPeriod,
    bool HasErasureProvider,
    bool HasExportProvider,
    bool HasRetentionSweeper,
    IReadOnlyList<string> Findings);

/// <summary>
/// A retention period that something other than an <c>IRetentionSweeper</c> keeps, so that the privacy audit does not
/// report it as a promise nobody keeps (23 Dec 2026).
/// <para>
/// What an erasure holds on to for complaints is the first. Its twelve months are counted from the erasure and not from
/// the day each record was made, so the cutoff date a sweeper is handed would take the wrong rows; the erased account is
/// gone through again instead.
/// </para>
/// </summary>
/// <param name="PolicyName">The recovery policy whose period is kept.</param>
public sealed record RetentionKeptElsewhere(string PolicyName);

/// <summary>
/// Checks that every module's data has an owner, a retention period, and a way to be erased and
/// exported.
/// <para>
/// The point is the gaps, not the coverage. A module with personal data and no erasure provider is a
/// module that cannot honour a deletion request, and until something enumerates the modules and asks,
/// nobody finds out until a request arrives.
/// </para>
/// </summary>
public interface IPrivacyAuditor
{
    Task<IReadOnlyList<PrivacyAuditEntry>> AuditAsync(CancellationToken cancellationToken = default);
}
