using System.Text.Json;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Jobs.Infrastructure.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>Somebody who can offer jobs, and the employer they offer them as.</summary>
public sealed record JobEmployer(ListingPerson Owner, Guid Id);

/// <summary>What is stored about a job.</summary>
public sealed record StoredJob(JobStatus Status, DateTimeOffset? ClosedAt, int Revision);

/// <summary>Offers jobs over HTTP and lets their closing dates pass, on either database.</summary>
public static class JobClosingTestDriver
{
    public const string JobsRoot = "/api/v1/jobs";

    // Victoria, in Seychelles. Other tests have jobs there too, so a count means something only beside
    // the one before it.
    public const string JobCountry = "SC";
    public const double JobLatitude = -4.6191;
    public const double JobLongitude = 55.4513;

    public static async Task<JsonElement> SendToJobsAsync(this ListingPerson person, string path, object body) =>
        await DataAsync(await person.PostAsync(path, body));

    public static async Task<JobEmployer> HiringEmployerAsync(this ListingPerson owner)
    {
        var profile = await owner.SendToJobsAsync(
            $"{JobsRoot}/employers",
            new { displayName = "The Integration Suite", organizationType = "Company", countryCode = JobCountry });

        return new JobEmployer(owner, profile.GetProperty("employerId").GetGuid());
    }

    /// <summary>A job that closes in two weeks, unless it has no closing date or is still a draft.</summary>
    public static async Task<Guid> JobAsync(this JobEmployer employer, bool closes = true, bool publish = true)
    {
        ArgumentNullException.ThrowIfNull(employer);

        var job = (await employer.Owner.SendToJobsAsync($"{JobsRoot}/", new
        {
            employerId = employer.Id,
            title = "Night porter",
            description = "Full training is given, and the hours are regular.",
            categoryKey = "hospitality",
            jobType = "FullTime",
            experienceLevel = "Entry",
            countryCode = JobCountry,
            cityName = "Victoria",
            latitude = JobLatitude,
            longitude = JobLongitude
        })).GetProperty("jobId").GetGuid();

        if (publish)
        {
            await employer.Owner.SendToJobsAsync(
                $"{JobsRoot}/{job}/publish",
                new { closingAt = closes ? DateTimeOffset.UtcNow.AddDays(14) : (DateTimeOffset?)null });
        }

        return job;
    }

    /// <summary>Their closing date was three weeks ago, and the platform has looked since.</summary>
    public static async Task LetTheDatePassAsync(
        this WebApplicationFactory<Api.Program> factory, params Guid[] jobs)
    {
        var ids = jobs.Select(JobPostingId.From).ToList();
        DateTimeOffset? then = DateTimeOffset.UtcNow.AddDays(-21);

        await factory.ChangeAsync(db => db.Set<JobPosting>()
            .Where(job => ids.Contains(job.Id))
            .ExecuteUpdateAsync(row => row.SetProperty(job => job.ClosingAt, then)));

        await factory.CloseDueJobsAsync();
    }

    /// <summary>One pass of the platform's own sweep. Returns how many jobs it closed.</summary>
    public static Task<int> CloseDueJobsAsync(this WebApplicationFactory<Api.Program> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        return factory.Services.GetServices<IHostedService>().OfType<JobPostingExpirySweep>().Single().RunOnceAsync();
    }

    public static async Task<List<StoredJob>> StoredJobsAsync(
        this WebApplicationFactory<Api.Program> factory, params Guid[] jobs)
    {
        var ids = jobs.Select(JobPostingId.From).ToList();
        var rows = await factory.ReadAsync(db => db.Set<JobPosting>().AsNoTracking()
            .Where(job => ids.Contains(job.Id))
            .ToListAsync());

        return
        [
            .. ids.Select(id => rows.Single(job => job.Id == id))
                .Select(job => new StoredJob(job.Status, job.ClosedAt, job.Revision))
        ];
    }
}
