using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The order of the reviewers' queue on PostgreSQL, which sorts and compares statuses in its own way. What the queue
/// shows is in <see cref="CheckQueueTests"/>. Skipped unless <see cref="PostgresTestDatabase"/> names a migrated,
/// disposable database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CheckQueuePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private static readonly UserId Reviewer = UserId.New();
    private static readonly DateTimeOffset Sent = new(2020, 1, 1, 9, 0, 0, TimeSpan.Zero);

    public CheckQueuePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task What_the_team_can_decide_comes_first_and_the_oldest_deadline_leads()
    {
        var later = Check(TimeSpan.FromDays(3));
        var sooner = Check(TimeSpan.FromDays(2));
        var withoutDeadline = Check(null);
        var waiting = Check(TimeSpan.FromDays(1));
        waiting.RequestMoreInformation(Reviewer, "Compliance", "Please send the back of the card.", Sent);
        var refused = Check(TimeSpan.FromDays(1));
        refused.Reject(
            Reviewer, "Compliance", VerificationRejectionReason.ILLEGIBLE_DOCUMENT, "Too dark to read.", Sent);
        VerificationRequest[] ours = [later, sooner, withoutDeadline, waiting, refused];

        using var scope = Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<DiasporaDbContext>().AddRange(ours);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        (await ListAsync()).Should().Equal(sooner.Id, later.Id, withoutDeadline.Id, waiting.Id);
        (await ListAsync(overdueOnly: true)).Should().Equal(sooner.Id, later.Id);
        (await ListAsync(VerificationStatus.NeedMoreInfo)).Should().Equal(waiting.Id);
        (await ListAsync(VerificationStatus.Rejected, overdueOnly: true)).Should().BeEmpty();

        async Task<IEnumerable<VerificationRequestId>> ListAsync(
            VerificationStatus? status = null, bool overdueOnly = false)
        {
            var queue = await scope.ServiceProvider.GetRequiredService<IVerificationRequestRepository>().ListQueueAsync(
                new PaginationRequest { Page = 1, PageSize = 50 },
                VerificationType.Contributor,
                status,
                overdueOnly: overdueOnly,
                asOf: Sent.AddDays(10));

            return queue.Items.Select(check => check.Id).Where(id => ours.Any(check => check.Id == id));
        }
    }

    private static VerificationRequest Check(TimeSpan? reviewSla)
    {
        var check = VerificationRequest.Open(UserId.New(), VerificationType.Contributor, Sent);
        check.Queue(Sent, reviewSla);

        return check;
    }
}
