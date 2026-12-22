using Diaspora.Modules.Notifications.Application.Digests;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Notifications.Infrastructure.Hosting;

/// <summary>
/// Puts together the daily and weekly pushes that are due.
/// <para>
/// <b>Asks who has something waiting, not whose schedule says now.</b> Every waiting message knows when its
/// member's next push goes out, so a member with nothing waiting costs nothing, and a time zone is worked
/// out once, when the message is held.
/// </para>
/// <para>
/// One scope and one save for each member. A save that fails because the member was reading the same message
/// at that moment costs them five minutes, and nobody else anything.
/// </para>
/// </summary>
public sealed class NotificationDigestSweep : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<NotificationOptions> _options;
    private readonly ILogger<NotificationDigestSweep> _logger;

    public NotificationDigestSweep(
        IServiceScopeFactory scopes,
        IOptions<NotificationOptions> options,
        ILogger<NotificationDigestSweep> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = _options.Value;

        if (!options.EnableDigestSweep)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.DigestSweepMinutes));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunOnceAsync(stoppingToken);
        }
    }

    /// <summary>
    /// Runs one pass and returns how many pushes it put together. Public so the test suite can drive it
    /// without a timer.
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var prepared = 0;

        try
        {
            var seen = new HashSet<UserId>();
            var batchSize = _options.Value.DigestBatchSize;

            while (true)
            {
                var due = await ListDueAsync(batchSize, cancellationToken);

                // A member whose turn failed is still due, so the pass ends when a batch brings nobody new.
                var members = due.Where(seen.Add).ToList();

                foreach (var member in members)
                {
                    if (await RunForAsync(member, cancellationToken))
                    {
                        prepared++;
                    }
                }

                if (members.Count == 0 || due.Count < batchSize)
                {
                    break;
                }
            }

            if (prepared > 0)
            {
                _logger.LogInformation("Put together {Count} daily or weekly pushes.", prepared);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LogError(exception, "A digest pass failed. The loop continues.");
        }

        return prepared;
    }

    private async Task<IReadOnlyList<UserId>> ListDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var services = scope.ServiceProvider;

        return await services.GetRequiredService<IHeldNotifications>().ListRecipientsDueAsync(
            services.GetRequiredService<IClock>().UtcNow, batchSize, cancellationToken);
    }

    private async Task<bool> RunForAsync(UserId member, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();

            return await scope.ServiceProvider.GetRequiredService<NotificationDigestRunner>()
                .RunAsync(member, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LogError(
                exception, "The daily or weekly push for member {UserId} was not put together. It still waits.",
                member.Value);

            return false;
        }
    }
}
