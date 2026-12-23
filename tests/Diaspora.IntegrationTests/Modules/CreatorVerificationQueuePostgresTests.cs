using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Repositories;
using Diaspora.Modules.Creator.Domain.Verification;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The order of a reviewer's list on PostgreSQL. It comes from a date in the application's trail, which
/// the database looks up as it sorts, and SQLite keeps dates in another form. Everything else about the
/// list is in <see cref="CreatorVerificationReviewTests"/>. Skipped unless
/// <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CreatorVerificationQueuePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private static readonly Guid Staff = Guid.NewGuid();

    public CreatorVerificationQueuePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task Whoever_has_waited_longest_comes_first()
    {
        // Handed in before the other two and refused, so what waits is the appeal, which came last.
        var appealed = Application(application =>
        {
            application.AttachEvidence(Guid.NewGuid(), "portfolio", "Portfolio 1", Day(1))
                .IsSuccess.Should().BeTrue();
            Done(application.Submit(["identity-verified"], [], "I write about moving to Leeds.", null, Day(1)));
            Done(application.RequestInformation(Staff, ["A link to your column"], Day(16), Day(2)));
            Done(application.Submit(["identity-verified"], [], null, null, Day(3)));
            Done(application.BeginReview(Staff, Day(4)));
            Done(application.Reject(Staff, "Too few pieces so far.", Day(5)));
            Done(application.Appeal("I have published three more.", Day(20)));
        });
        var untouched = Application(application => Done(application.Submit([], [], null, null, Day(10))));
        var pickedUp = Application(application =>
        {
            Done(application.Submit([], [], null, null, Day(6)));
            Done(application.BeginReview(Staff, Day(15)));
        });

        await SaveAsync(appealed, untouched, pickedUp);

        var listed = await ListAsync(state: null);
        var ours = listed
            .Where(application => new[] { appealed.Id, untouched.Id, pickedUp.Id }.Contains(application.Id))
            .ToList();

        ours.Select(application => application.Id).Should().Equal(pickedUp.Id, untouched.Id, appealed.Id);
        ours.Select(application => application.WaitingSince).Should().Equal(Day(6), Day(10), Day(20));

        // What a reviewer reads comes in separate queries, each of which has to find the same page.
        var read = ours[^1];
        read.Evidence.Should().ContainSingle().Which.Label.Should().Be("Portfolio 1");
        read.InformationRequests.Should().ContainSingle().Which.Text.Should().Be("A link to your column");
        read.AppealReason.Should().Be("I have published three more.");
        read.MayBeDecidedBy(Staff).IsFailure.Should().BeTrue("they refused it");

        (await ListAsync(CreatorVerificationState.AppealPending))
            .Should().OnlyContain(application => application.State == CreatorVerificationState.AppealPending)
            .And.Contain(application => application.Id == appealed.Id);
    }

    private static DateTimeOffset Day(int day) => new(2020, 1, day, 9, 0, 0, TimeSpan.Zero);

    private static CreatorVerificationApplication Application(Action<CreatorVerificationApplication> story)
    {
        var application = CreatorVerificationApplication.Start(
            CreatorVerificationApplicationId.From(Guid.NewGuid()),
            CreatorId.From(Guid.NewGuid()),
            Guid.NewGuid(),
            Day(1));

        story(application);

        return application;
    }

    private async Task SaveAsync(params CreatorVerificationApplication[] applications)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        foreach (var application in applications)
        {
            db.Add(CreatorProfile.Open(application.CreatorId, application.UserId, "Ama Mensah", "GB", Day(1)));
            db.Add(application);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task<IReadOnlyList<CreatorVerificationApplication>> ListAsync(CreatorVerificationState? state)
    {
        using var scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ICreatorVerificationRepository>()
            .ListForReviewAsync(state, take: 100);
    }

    private static void Done(Result step) => step.IsSuccess.Should().BeTrue(step.Error.Code);
}
