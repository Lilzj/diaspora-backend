using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Options;
using Diaspora.Persistence;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Notifications.Persistence.Repositories;

/// <summary>EF Core repository for communication preferences.</summary>
public sealed class NotificationPreferenceRepository : INotificationPreferenceRepository
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IOptions<NotificationOptions> _options;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public NotificationPreferenceRepository(
        DiasporaDbContext dbContext,
        IOptions<NotificationOptions> options,
        IGuidGenerator guids,
        IClock clock)
    {
        _dbContext = dbContext;
        _options = options;
        _guids = guids;
        _clock = clock;
    }

    private DbSet<NotificationPreference> Preferences => _dbContext.Set<NotificationPreference>();

    public async Task<NotificationPreference?> FindAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userId);

        return await Preferences
            .Include(preference => preference.Channels)
            .Include(preference => preference.Categories)
            .FirstOrDefaultAsync(preference => preference.UserId == userId, cancellationToken);
    }

    public async Task<NotificationPreference> GetOrCreateAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userId);

        var tracked = _dbContext.ChangeTracker
            .Entries<NotificationPreference>()
            .Select(entry => entry.Entity)
            .FirstOrDefault(preference => preference.UserId == userId);

        if (tracked is not null)
        {
            return tracked;
        }

        if (await FindAsync(userId, cancellationToken) is { } existing)
        {
            return existing;
        }

        var preference = NotificationPreference.CreateDefault(
            NotificationPreferenceId.From(_guids.NewSequentialGuid()),
            userId,
            _clock.UtcNow,
            _options.Value.DefaultLanguage,
            _options.Value.DefaultTimeZoneId);

        await Preferences.AddAsync(preference, cancellationToken);

        return preference;
    }

    public async Task AddAsync(
        NotificationPreference preference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preference);

        await Preferences.AddAsync(preference, cancellationToken);
    }

    public void Update(NotificationPreference preference)
    {
        ArgumentNullException.ThrowIfNull(preference);

        NotificationAggregateUpdater.MarkDirty(_dbContext, preference);
    }
}
