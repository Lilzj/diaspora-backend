using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Jobs.Domain.Enums;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A job closes when its closing date passes, on PostgreSQL (24 Dec 2026).
/// <para>
/// Nobody waits for this sweep. A query that SQLite runs and PostgreSQL does not would leave every job open, and only
/// the log would say so. What closing means is in <see cref="JobsCloseOnTimeTests"/>. Skipped unless
/// <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class JobsCloseOnTimePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    public JobsCloseOnTimePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task On_postgres_a_job_whose_date_has_passed_is_closed_and_an_open_one_is_left_alone()
    {
        var employer = await Factory.Person((await RegisterVerifiedMemberAsync()).Auth).HiringEmployerAsync();
        var ended = await employer.JobAsync();
        var open = await employer.JobAsync();

        await Factory.LetTheDatePassAsync(ended);

        (await Factory.StoredJobsAsync(ended, open)).Select(job => job.Status)
            .Should().Equal(JobStatus.Expired, JobStatus.Open);
    }
}
