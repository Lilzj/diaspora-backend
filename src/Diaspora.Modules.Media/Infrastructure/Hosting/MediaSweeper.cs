using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Observability;
using Diaspora.Modules.Media.Options;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Media.Infrastructure.Hosting;

/// <summary>
/// Collects what uploads leave behind.
/// <para>
/// <b>The component every hand-rolled upload endpoint discovers it needed, eighteen months
/// late.</b> Three populations accumulate silently, and none of them shows up in any metric
/// that anyone watches, because every request involved succeeded:
/// </para>
/// <list type="number">
/// <item><b>Expired sessions.</b> A member starts a 200 MB upload on a train, loses signal at
/// 60%, and never comes back. The parts sit in storage forever.</item>
/// <item><b>Orphaned assets.</b> A vertical uploads a photograph, then fails to save the
/// listing that would have owned it. The photograph is stored, valid, processed and referenced
/// by nothing. Every module is asked first (23 Dec 2026): one that a row still names was never claimed,
/// and is claimed now.</item>
/// <item><b>Deleted assets.</b> Soft-deleted rows whose bytes are still paid for. Promised here from
/// the start and never swept until 21 Dec 2026: every upload a member deleted kept its file, its name
/// and its caption for good.</item>
/// </list>
/// <para>
/// The module registers this itself, from <c>ConfigureServices</c>, because it cannot edit
/// <c>Program.cs</c> — the contributor model working as intended rather than a hole in it, and
/// the same mechanism the Location module uses for its catalogue seeder.
/// </para>
/// <para>
/// Storage first, row second, everywhere. A row removed before its bytes leaves an object
/// nothing will ever look for again.
/// </para>
/// </summary>
public sealed class MediaSweeper : BackgroundService
{
    /// <summary>
    /// How many of each population one pass handles. Bounded so a sweep that finds a backlog
    /// of fifty thousand orphans does not hold a database connection for an hour — it takes a
    /// bite, and the next pass takes the next.
    /// </summary>
    private const int BatchSize = 100;

    private readonly IServiceScopeFactory _scopes;
    private readonly MediaUploadOptions _options;
    private readonly ILogger<MediaSweeper> _logger;

    public MediaSweeper(
        IServiceScopeFactory scopes,
        IOptions<MediaUploadOptions> options,
        ILogger<MediaSweeper> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableSweeper)
        {
            _logger.LogInformation("MediaSweeper is disabled by configuration.");

            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.SweepIntervalMinutes));

        // A short delay before the first pass so the sweep does not compete with startup —
        // migrations, seeding and the first burst of traffic all land in the same window.
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);

        using var timer = new PeriodicTimer(interval);

        do
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // A failed sweep must not kill the loop. The next pass tries again, and the
                // populations it collects are not urgent — they are expensive, not broken.
                _logger.LogError(exception, "The media sweep failed; it will run again.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass over all three populations. Public so a test can drive it directly.</summary>
    public async Task SweepAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _scopes.CreateScope();

        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var storage = scope.ServiceProvider.GetRequiredService<StorageProviderRegistry>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var now = clock.UtcNow;

        await SweepExpiredSessionsAsync(scope, storage, now, cancellationToken);
        await SweepOrphanedAssetsAsync(scope, storage, now, cancellationToken);
        await SweepDeletedAssetsAsync(scope, now, cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task SweepExpiredSessionsAsync(
        IServiceScope scope,
        StorageProviderRegistry storage,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var sessions = scope.ServiceProvider.GetRequiredService<IUploadSessionRepository>();
        var expired = await sessions.FindExpiredAsync(now, BatchSize, cancellationToken);

        foreach (var session in expired)
        {
            var provider = storage.Resolve(session.StorageProvider);

            if (provider.IsSuccess)
            {
                await provider.Value.DeletePrefixAsync(
                    session.StorageContainer,
                    StorageKey.UploadPrefix(session.Id.Value),
                    cancellationToken);
            }

            session.Expire();
        }

        if (expired.Count > 0)
        {
            _logger.LogInformation(
                "Swept {Count} expired upload session(s) and their staged parts.", expired.Count);
        }
    }

    /// <summary>
    /// Removes assets nothing ever claimed.
    /// <para>
    /// The grace period is deliberately longer than the session lifetime. A member who uploads
    /// photographs, closes the app and finishes the listing the next morning must not find them
    /// gone — every composer in the client persists a draft and expects precisely that.
    /// </para>
    /// <para>
    /// <b>Nothing is deleted on half an answer</b> (23 Dec 2026). When a module cannot say what its rows name, this
    /// pass leaves every unclaimed upload where it is and the next one asks again.
    /// </para>
    /// </summary>
    private async Task SweepOrphanedAssetsAsync(
        IServiceScope scope,
        StorageProviderRegistry storage,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var assets = scope.ServiceProvider.GetRequiredService<IMediaAssetRepository>();

        var cutoff = now.AddHours(-Math.Max(1, _options.OrphanGraceHours));
        var unclaimed = await assets.FindOrphansAsync(cutoff, BatchSize, cancellationToken);

        if (!await TryClaimWhatIsNamedAsync(scope, unclaimed, cancellationToken))
        {
            return;
        }

        var orphans = unclaimed.Where(asset => !asset.Owner.IsAssigned).ToList();

        foreach (var asset in orphans)
        {
            var provider = storage.Resolve(asset.Location.Provider);

            if (provider.IsSuccess)
            {
                // The prefix, not the key: one call removes the original and every rendition.
                await provider.Value.DeletePrefixAsync(
                    asset.Location.Container, asset.Location.Key.Prefix, cancellationToken);
            }

            assets.Remove(asset);
        }

        if (orphans.Count > 0)
        {
            MediaTelemetry.OrphansCollected.Add(orphans.Count);

            // Logged at warning rather than information: a steady stream of orphans means a
            // vertical is uploading and forgetting to attach, which is a bug in that vertical
            // and is invisible in every other signal.
            _logger.LogWarning(
                "Collected {Count} unclaimed media asset(s) older than {Hours}h. A rising " +
                "count means a module is uploading without attaching.",
                orphans.Count, _options.OrphanGraceHours);
        }
    }

    /// <summary>
    /// The last look before an upload is deleted because nothing claimed it (23 Dec 2026): asks every module which of
    /// these its rows still name, and claims those for them.
    /// <para>
    /// For what was saved before its module learned to claim its files, and for a claim that went wrong since. A row
    /// holds what a client sent, so a file is claimed only when it is the upload of somebody the row belongs to.
    /// </para>
    /// </summary>
    /// <returns>False when a module could not answer.</returns>
    private async Task<bool> TryClaimWhatIsNamedAsync(
        IServiceScope scope,
        IReadOnlyList<MediaAsset> unclaimed,
        CancellationToken cancellationToken)
    {
        if (unclaimed.Count == 0)
        {
            return true;
        }

        var byId = unclaimed.ToDictionary(asset => asset.Id.Value);
        var named = new List<FileInUse>();

        try
        {
            foreach (var module in scope.ServiceProvider.GetServices<IFilesInUse>())
            {
                named.AddRange(await module.FindAsync([.. byId.Keys], cancellationToken));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                exception,
                "A module could not say which uploads its rows name. No unclaimed upload was deleted; the next " +
                "pass asks again.");

            return false;
        }

        var claimed = 0;

        foreach (var file in named)
        {
            if (byId.TryGetValue(file.MediaId, out var asset) &&
                !asset.Owner.IsAssigned &&
                file.Members.Contains(asset.UploadedBy.Value))
            {
                asset.AttachTo(MediaOwner.Create(file.OwnerType, file.OwnerId), file.Role);
                claimed++;
            }
        }

        if (claimed > 0)
        {
            // A warning, for the reason the one above is: after the first passes this should say nothing, and a
            // module that keeps appearing here is not claiming what it saves.
            _logger.LogWarning(
                "{Count} upload(s) nothing had claimed are named by a row and were claimed for it instead of " +
                "being deleted.",
                claimed);
        }

        return true;
    }

    /// <summary>
    /// Removes what members deleted, once its grace is over: the files, then the rows (21 Dec 2026).
    /// <para>
    /// Last of the three, because the orphan pass above is one of the ways an asset becomes deleted. A
    /// row is purged only once its files are gone; an asset whose storage provider this host no longer
    /// has keeps its row, which is the only record of where its file lives, and is reported rather than
    /// guessed at.
    /// </para>
    /// </summary>
    private async Task SweepDeletedAssetsAsync(
        IServiceScope scope, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var assets = scope.ServiceProvider.GetRequiredService<IMediaAssetRepository>();

        var cutoff = now.AddHours(-Math.Max(1, _options.DeletedGraceHours));
        var deleted = await assets.FindDeletedAsync(cutoff, BatchSize, cancellationToken);

        if (deleted.Count == 0)
        {
            return;
        }

        var (erased, unreachable) = await scope.ServiceProvider.GetRequiredService<MediaEraser>()
            .EraseDeletedAsync(deleted, cancellationToken);

        if (erased > 0)
        {
            _logger.LogInformation(
                "Removed {Count} deleted media asset(s) and their files, deleted more than {Hours}h ago.",
                erased, _options.DeletedGraceHours);
        }

        if (unreachable > 0)
        {
            _logger.LogWarning(
                "{Count} deleted media asset(s) are stored with a provider this host does not have, so " +
                "their files cannot be removed. Their rows are kept until it is configured again.",
                unreachable);
        }
    }
}
