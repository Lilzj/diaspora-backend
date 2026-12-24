using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Jobs.Options;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Jobs.Infrastructure.Hosting;

/// <summary>
/// Closes jobs whose closing date has passed.
/// <para>
/// <b>Nothing did until 23 Dec 2026.</b> A job past its date refused applications, and people went on finding it:
/// search and the counts go by the status, which only its employer ever changed.
/// </para>
/// <para>
/// One pass as the application starts, then one at each interval. A pass takes a bounded number, the oldest first,
/// so a long backlog is worked through over several.
/// </para>
/// </summary>
public sealed class JobPostingExpirySweep : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<JobOptions> _options;
    private readonly ILogger<JobPostingExpirySweep> _logger;

    public JobPostingExpirySweep(
        IServiceScopeFactory scopes, IOptions<JobOptions> options, ILogger<JobPostingExpirySweep> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.EnableBackgroundSweeps)
        {
            return;
        }

        using var timer = new PeriodicTimer(
            TimeSpan.FromMinutes(Math.Max(1, _options.Value.ExpirySweepIntervalMinutes)));

        do
        {
            await RunOnceAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass. Returns how many jobs it closed. Public so that a test can run it without the timer.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _scopes.CreateScope();

            var postings = scope.ServiceProvider.GetRequiredService<IJobPostingRepository>();
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;

            var due = await postings.GetExpiredAsync(now, _options.Value.ExpirySweepBatchSize, cancellationToken);

            if (due.Count == 0)
            {
                return 0;
            }

            foreach (var posting in due)
            {
                posting.Expire(now);
            }

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Closed {Count} job(s) whose closing date had passed.", due.Count);

            return due.Count;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
#pragma warning disable CA1031 // A failed pass must not stop the loop; the next one tries again.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LogError(exception, "Closing the jobs whose closing date had passed failed.");

            return 0;
        }
    }
}
