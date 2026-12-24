using Diaspora.Domain.Abstractions;
using Diaspora.Platform.Modules;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Logging;

namespace Diaspora.Operations.Privacy;

/// <summary>
/// Assembles a member's data across every registered <see cref="IDataExportProvider"/>.
/// <para>
/// <b>Scoped, and it does not open a scope of its own.</b> <see cref="PrivacyAuditor"/> does, because
/// it is a singleton that only counts providers and never touches a member's rows. These two are the
/// opposite case: they must run on the <em>caller's</em> <c>DbContext</c>, so that what a provider
/// changes is committed by the caller's unit of work.
/// </para>
/// </summary>
public sealed class PersonalDataExportService : IPersonalDataExportService
{
    private readonly ModuleRegistry _modules;
    private readonly IReadOnlyList<IDataExportProvider> _providers;
    private readonly IClock _clock;
    private readonly ILogger<PersonalDataExportService> _logger;

    public PersonalDataExportService(
        ModuleRegistry modules,
        IEnumerable<IDataExportProvider> providers,
        IClock clock,
        ILogger<PersonalDataExportService> logger)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _modules = modules;
        _providers = [.. providers];
        _clock = clock;
        _logger = logger;
    }

    public async Task<PersonalDataExport> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var sections = new List<ExportSection>();

        foreach (var provider in _providers.OrderBy(p => p.Module, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                foreach (var section in await provider.ExportAsync(userId, cancellationToken))
                {
                    sections.Add(Withholding(section));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A module that cannot produce its section must not cost the member the other twenty.
                // It is logged and reported as unavailable, which is what it is.
                _logger.LogError(
                    exception,
                    "The {Module} module failed to produce its export section.",
                    provider.Module);

                sections.Add(new ExportSection(provider.Module, "(unavailable)", []));
            }
        }

        return new PersonalDataExport(userId, _clock.UtcNow, sections, Uncovered(_providers.Select(p => p.Module)));
    }

    /// <summary>
    /// A withheld section carries its reason and nothing else (21 Dec 2026). A provider that put records
    /// in one has made a mistake the member must not pay for: the records are what it withholds, and
    /// their number alone says whether there were any. Stripped here, and logged, so the provider can be
    /// put right.
    /// </summary>
    private ExportSection Withholding(ExportSection section)
    {
        if (section.WithheldReason is null || section.Records.Count == 0)
        {
            return section;
        }

        _logger.LogWarning(
            "The {Module} module put {Count} record(s) in its withheld '{DataSet}' section. They were left out.",
            section.Module,
            section.Records.Count,
            section.DataSet);

        return section with { Records = [] };
    }

    private string[] Uncovered(IEnumerable<string> covered)
    {
        var have = covered.ToHashSet(StringComparer.OrdinalIgnoreCase);

        return _modules.Modules
            .Select(module => module.Name)
            .Where(name => !have.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }
}

/// <summary>
/// Runs an erasure across every registered <see cref="IDataErasureProvider"/>.
/// <para>
/// Scoped for the reason above, and it matters more here than for the export. An erasure provider
/// mutates a tracked aggregate; if this service resolved its providers from a scope of its own, those
/// changes would sit in a <c>DbContext</c> nobody saves and the erasure would silently do nothing —
/// while every <c>ExecuteDelete</c> beside it, which bypasses the change tracker, appeared to work.
/// That is exactly what the first draft did, and the runtime probe is what caught it: sessions and
/// devices gone, the account untouched, and the receipt reporting success.
/// </para>
/// <para>
/// <b>Providers run in stages (21 Dec 2026):</b> content, then stored files, then the account — each
/// provider's <see cref="IDataErasureProvider.Stage"/>, and module-name order inside a stage. Before
/// stages the order was Identity last and everything else alphabetical, which put Media ahead of
/// Notifications, Providers, Recommendations and Trust: the files would have gone before the modules that
/// still had to find them.
/// </para>
/// <para>
/// <b>An erasure also switches the scope's <see cref="IErasureContext"/> on</b>, and leaves it on: from
/// then until the scope ends, no save stamps the member onto a row, and the member counts as erased to
/// anything asking <see cref="IErasedMemberCheck"/>. A preview changes nothing and switches nothing.
/// </para>
/// <para>
/// <b>A provider that loses a race is asked again (22 Dec 2026)</b>, <see cref="AttemptsPerProvider"/>
/// times in all. Somebody editing one of the member's events at that very moment fails the module's save
/// on the row's concurrency check, and nobody else would ask again: the sweep anonymises the account
/// whatever a module answered, and what the module had not erased was left for somebody to finish by hand.
/// Any other failure is reported at once, as before: asked twice, it would only fail twice.
/// </para>
/// <para>
/// <b>An account is gone through again when the time of something it left is up (23 Dec 2026)</b>:
/// <see cref="EraseAgainAsync"/>. The providers and their order are the same. What differs is what they hear
/// when they ask whether something still has to wait.
/// </para>
/// </summary>
public sealed class AccountErasureService : IAccountErasureService
{
    /// <summary>What one run is for. A preview changes nothing; a second erasure is nobody's news.</summary>
    private enum Run
    {
        Preview,
        Erase,
        EraseAgain
    }

    /// <summary>
    /// The module that must go last, whatever it declares.
    /// <para>
    /// Every other provider looks the member up while it works. Anonymising the identity first would
    /// leave the rest erasing on behalf of somebody the platform can no longer resolve — and silently,
    /// because a lookup that returns nothing is indistinguishable from a member who held nothing.
    /// Identity declares <see cref="ErasureStage.Identity"/> now; the rule by name is kept so a provider
    /// under that name can never run early by forgetting to.
    /// </para>
    /// </summary>
    private const string IdentityModule = "Identity";

    /// <summary>
    /// How many times one provider is asked while it keeps losing races, the first time included. Two
    /// people editing one row in the same instant is rare, and three times running says something other
    /// than chance is holding it, which somebody should look at.
    /// </summary>
    public const int AttemptsPerProvider = 3;

    private readonly ModuleRegistry _modules;
    private readonly IReadOnlyList<IDataErasureProvider> _providers;
    private readonly IErasureContext _erasure;
    private readonly IClock _clock;
    private readonly ILogger<AccountErasureService> _logger;

    public AccountErasureService(
        ModuleRegistry modules,
        IEnumerable<IDataErasureProvider> providers,
        IErasureContext erasure,
        IClock clock,
        ILogger<AccountErasureService> logger)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _modules = modules;
        _providers = [.. providers];
        _erasure = erasure;
        _clock = clock;
        _logger = logger;
    }

    public Task<AccountErasureReceipt> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(userId, Run.Preview, cancellationToken);

    public Task<AccountErasureReceipt> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(userId, Run.Erase, cancellationToken);

    public Task<AccountErasureReceipt> EraseAgainAsync(
        Guid userId, bool complaintsPeriodOver, CancellationToken cancellationToken = default)
    {
        _erasure.BeginAgain(userId, complaintsPeriodOver);

        return RunAsync(userId, Run.EraseAgain, cancellationToken);
    }

    private async Task<AccountErasureReceipt> RunAsync(
        Guid userId, Run run, CancellationToken cancellationToken)
    {
        var preview = run == Run.Preview;

        var ordered = _providers
            .OrderBy(StageOf)
            .ThenBy(provider => provider.Module, StringComparer.Ordinal)
            .ToArray();

        if (!preview)
        {
            // Before the first provider, so its saves already stamp nobody, and on for the rest of the
            // scope, so the caller's save after this returns does too. See IErasureContext.
            _erasure.Begin(userId);
        }

        var results = new List<ErasureResult>();
        var failures = new List<string>();

        foreach (var provider in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                results.AddRange(preview
                    ? await provider.PreviewAsync(userId, cancellationToken)
                    : await EraseAsync(provider, userId, cancellationToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Recorded and carried on. Stopping here would leave the member partly erased with
                // nothing saying where it stopped, which is the one outcome worse than a failed module.
                _logger.LogError(
                    exception,
                    "The {Module} module failed to {Action} a member's data.",
                    provider.Module,
                    preview ? "preview erasure of" : "erase");

                failures.Add(provider.Module);
            }
        }

        var covered = ordered.Select(provider => provider.Module).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var uncovered = _modules.Modules
            .Select(module => module.Name)
            .Where(name => !covered.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        if (run == Run.Erase)
        {
            _logger.LogWarning(
                "Erased member {UserId}: {Acted} result(s), {Uncovered} module(s) had no provider, {Failed} failed.",
                userId,
                results.Count,
                uncovered.Length,
                failures.Count);
        }
        else if (run == Run.EraseAgain)
        {
            // Every day while a review goes on, so not a warning. A module that failed has said so above.
            _logger.LogInformation(
                "Went through erased member {UserId} again: {Waiting} result(s) still waiting for a review, {Failed} failed.",
                userId,
                results.Count(result => result.Until == ErasureRetentionEnd.ReviewEnds),
                failures.Count);
        }

        return new AccountErasureReceipt(
            userId,
            preview ? null : _clock.UtcNow,
            preview,
            results,
            uncovered,
            failures);
    }

    /// <summary>
    /// One provider's erasure, asked for again while it loses races.
    /// <para>
    /// <b>Safe because of two things providers already promise.</b> They finish a job that was half done
    /// rather than doubling it, and a phase that failed has let go of everything it staged, changed or
    /// read (<c>ErasureStaging.SaveStagedAsync</c>), so the next attempt reads what the database holds
    /// now, the other person's edit included. The answer kept is the last attempt's: a phase an earlier
    /// attempt had already saved has nothing left to report.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        IDataErasureProvider provider, Guid userId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await provider.EraseAsync(userId, cancellationToken);
            }
            catch (ConcurrencyConflictException conflict) when (attempt < AttemptsPerProvider)
            {
                cancellationToken.ThrowIfCancellationRequested();

                _logger.LogInformation(
                    conflict,
                    "The {Module} module lost a race while erasing a member (attempt {Attempt} of {Attempts}). Asking it again.",
                    provider.Module,
                    attempt,
                    AttemptsPerProvider);
            }
        }
    }

    /// <summary>
    /// The stage a provider runs in: what it declares, except that the provider named Identity is always
    /// last.
    /// </summary>
    private static ErasureStage StageOf(IDataErasureProvider provider) =>
        IsIdentity(provider.Module) ? ErasureStage.Identity : provider.Stage;

    private static bool IsIdentity(string module) =>
        string.Equals(module, IdentityModule, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Asks every registered <see cref="IAccountDeletionBlockerProvider"/> what the member must settle
/// before their account is deleted (21 Dec 2026).
/// <para>
/// <b>A module that cannot answer blocks the deletion.</b> The erasure service carries on past a
/// failed module because stopping would leave a member half erased; this is the opposite case. A
/// refusal here costs the member a retry, and a provider that threw and was skipped would let an
/// account holding money be erased with the money still in it.
/// </para>
/// <para>
/// Scoped, for the reason above: the providers read through the caller's repositories.
/// </para>
/// </summary>
public sealed class AccountDeletionBlockerService : IAccountDeletionBlockerService
{
    private readonly IReadOnlyList<IAccountDeletionBlockerProvider> _providers;
    private readonly ILogger<AccountDeletionBlockerService> _logger;

    public AccountDeletionBlockerService(
        IEnumerable<IAccountDeletionBlockerProvider> providers,
        ILogger<AccountDeletionBlockerService> logger)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(logger);

        _providers = [.. providers];
        _logger = logger;
    }

    public async Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var blockers = new List<AccountDeletionBlocker>();

        foreach (var provider in _providers.OrderBy(provider => provider.Module, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                blockers.AddRange(await provider.FindAsync(userId, cancellationToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(
                    exception,
                    "The {Module} module could not say what a member must settle before deletion.",
                    provider.Module);

                blockers.Add(new AccountDeletionBlocker(
                    provider.Module,
                    AccountDeletionBlockerKind.CheckUnavailable,
                    "We could not check everything your account holds just now, so it cannot be deleted yet. Try again in a few minutes."));
            }
        }

        return blockers;
    }
}
