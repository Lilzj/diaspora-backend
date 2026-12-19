using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Guides;
using Diaspora.Modules.Guides.Domain.Categories;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Guides.Extensibility.Categories;
using Diaspora.Modules.Guides.Options;
using Diaspora.Platform.Modules.Seeding;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Guides.Infrastructure.Hosting;

/// <summary>
/// Seeds the guide category catalogue from every registered contributor.
/// <para>
/// <b>Idempotent, matching on key.</b> A category whose key already exists is left entirely alone
/// — not renamed, not reordered, not re-described. That is deliberate: staff edit category names
/// in production, and a seeder that overwrote them on every deploy would quietly undo their work
/// every release. A contributor that genuinely needs to change an existing node does it through
/// the catalogue API, where somebody decided to.
/// </para>
/// <para>
/// <b>One exception: a name still in its seed's own words takes the seed's capitals.</b> The
/// catalogues were first seeded in Title Case, and the house writes names in sentence case (17 Dec
/// 2026). A row whose name differs from its seed's in letter case only is recased, and nothing
/// else on it changes; a name staff changed never matches. See <see cref="SeededNames"/>.
/// </para>
/// <para>
/// Runs once at startup rather than on a schedule, because the catalogue changes when code ships
/// and at no other time.
/// </para>
/// </summary>
public sealed class GuideCategorySeeder : BackgroundService, IReferenceDataSeeder
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<GuideOptions> _options;
    private readonly ILogger<GuideCategorySeeder> _logger;

    public GuideCategorySeeder(
        IServiceScopeFactory scopes,
        IOptions<GuideOptions> options,
        ILogger<GuideCategorySeeder> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    /// <summary>The module that owns this catalogue.</summary>
    public string Module => GuidesModuleMetadata.Name;

    /// <summary>B8's guide categories are the first of the module's three catalogues, and the only one a
    /// guide is refused without.</summary>
    public int Order => 0;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        SeedAsync(stoppingToken);

    /// <summary>
    /// Seeds the catalogue.
    /// <para>
    /// Public so the integration harness can re-invoke it after it has created the schema. A
    /// hosted service runs when the host starts, which in a test host is before the in-memory
    /// database exists; re-running is safe because the whole method is idempotent by contract.
    /// It is also the call a deployment whose migrations are applied by a separate job would
    /// make.
    /// </para>
    /// </summary>
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Value.SeedCategories)
        {
            return;
        }

        try
        {
            await SeedCatalogueAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutdown during startup. Nothing to report.
        }
#pragma warning disable CA1031 // A seeding failure must not take the host down. See below.
        catch (Exception exception)
        {
            // Logged rather than thrown. A catalogue that failed to seed leaves the module
            // degraded — a guide cannot be written without a category — but a host that refuses
            // to start takes Identity, Trust, Location, Media, Community and Providers down with
            // it over a table B8 alone needs.
            _logger.LogError(exception, "Seeding the guide category catalogue failed.");
        }
#pragma warning restore CA1031
    }

    private async Task SeedCatalogueAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();

        var contributors = scope.ServiceProvider
            .GetServices<IGuideCategoryContributor>()
            .OrderBy(contributor => contributor.Order)
            .ToList();

        if (contributors.Count == 0)
        {
            return;
        }

        var repository = scope.ServiceProvider.GetRequiredService<IGuideCategoryRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var guids = scope.ServiceProvider.GetRequiredService<IGuidGenerator>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();

        var held = await repository.ListAsync(includeInactive: true, cancellationToken);
        var existing = new HashSet<string>(held.Select(category => category.Key), StringComparer.Ordinal);

        // Collected across every contributor before anything is created, because a child names
        // its parent by key and the parent may come from a different contributor.
        var seeds = contributors
            .SelectMany(contributor => contributor.GetCategories())
            .ToList();

        // The nodes this pass creates, tracked explicitly rather than inferred afterwards.
        // Inferring them from a timestamp or an unset field is the shape that counts twenty-one
        // categories, logs "Seeded 21", and adds none of them.
        var created = new List<GuideCategory>();

        // Roots first, then children, so a parent always exists by the time a child names it.
        foreach (var seed in seeds.Where(seed => seed.ParentKey is null))
        {
            Create(seed, existing, guids, clock, created);
        }

        foreach (var seed in seeds.Where(seed => seed.ParentKey is not null))
        {
            if (!existing.Contains(seed.ParentKey!))
            {
                _logger.LogWarning(
                    "Guide category '{Key}' names parent '{ParentKey}', which no contributor supplied.",
                    seed.Key,
                    seed.ParentKey);

                continue;
            }

            Create(seed, existing, guids, clock, created);
        }

        foreach (var category in created)
        {
            await repository.AddAsync(category, cancellationToken);
        }

        var recased = await RecaseAsync(repository, seeds, held, cancellationToken);

        if (created.Count == 0 && recased == 0)
        {
            return;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Seeded {Count} guide categories; recased {Recased} seeded names.", created.Count, recased);
    }

    /// <summary>
    /// Gives a row the capitals its seed now writes, while its name is still the seed's own words
    /// (<see cref="SeededNames.DiffersOnlyInCase"/>). A name staff changed is left alone, and so is
    /// everything else on the row.
    /// </summary>
    private static async Task<int> RecaseAsync(
        IGuideCategoryRepository repository,
        List<GuideCategorySeed> seeds,
        IReadOnlyList<GuideCategory> held,
        CancellationToken cancellationToken)
    {
        var recased = 0;

        foreach (var row in held)
        {
            // Keys are normalised the way Create normalises them. When two contributors name one
            // key, the first one's words are the row's.
            var seed = seeds.Find(candidate =>
                string.Equals(candidate.Key?.Trim().ToLowerInvariant(), row.Key, StringComparison.Ordinal));

            if (seed is null || !SeededNames.DiffersOnlyInCase(row.Name, seed.Name))
            {
                continue;
            }

            // Listed untracked, so the row is loaded again to be changed.
            var category = await repository.GetByKeyAsync(row.Key, cancellationToken);

            if (category is not null
                && category.Update(seed.Name, category.Description, category.Icon, category.Order, category.ParentKey)
                    .IsSuccess)
            {
                recased++;
            }
        }

        return recased;
    }

    /// <summary>Creates one node, unless its key is already taken.</summary>
    private static void Create(
        GuideCategorySeed seed,
        HashSet<string> existing,
        IGuidGenerator guids,
        IClock clock,
        List<GuideCategory> created)
    {
        // The key is normalised by the aggregate, so a contributor supplying "Immigration" and
        // one supplying "immigration" collide on the same node rather than creating two.
        var normalized = seed.Key?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(normalized) || existing.Contains(normalized))
        {
            return;
        }

        var category = GuideCategory.Create(
            GuideCategoryId.From(guids.NewSequentialGuid()),
            normalized,
            seed.Name,
            clock.UtcNow,
            seed.Description,
            seed.Icon,
            seed.Order,
            seed.ParentKey);

        if (category.IsFailure)
        {
            return;
        }

        existing.Add(normalized);
        created.Add(category.Value);
    }
}
