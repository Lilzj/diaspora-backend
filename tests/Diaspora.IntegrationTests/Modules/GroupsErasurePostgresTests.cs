using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Providers.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Polls;
using Diaspora.Modules.CommunityProgramme.Domain.Volunteering;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Domain.Reviews;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// PR 4b's three providers — CommunityLife, CommunityProgramme and Providers — run by the platform's own
/// account erasure on PostgreSQL (22 Dec 2026).
/// <para>
/// The SQLite suite proves what each provider does; this proves the platform's erasure can run them where the
/// platform runs, one after another in one scope. They depend on that order: CommunityLife closes the
/// organisation before CommunityProgramme asks who is left to run its volunteer work. And their reads lean on
/// translations the two databases make differently — a member inside an owned list of speakers, invitees or
/// team members, an event's end inside its owned schedule, a vote found by any of a list of fingerprints.
/// Skipped unless <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class GroupsErasurePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Life = "/api/v1/community-life";
    private const string Programme = "/api/v1/communities";
    private const string Directory = "/api/v1/providers";

    private static readonly string[] Modules = ["CommunityLife", "CommunityProgramme", "Providers"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public GroupsErasurePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task The_platforms_erasure_runs_all_three_providers_on_postgres_and_leaves_the_groups_standing()
    {
        var member = await PersonAsync();
        var other = await PersonAsync();
        var waiting = await PersonAsync();

        var world = await SeedAsync(member, other, waiting);
        var id = UserId.From(member.Id);

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        AccountErasureReceipt preview;

        using (var scope = Factory.Services.CreateScope())
        {
            preview = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().PreviewAsync(member.Id);
        }

        preview.Failures.Should().NotContain(Modules,
            "every provider's preview runs on PostgreSQL; failures were {0}", string.Join(", ", preview.Failures));
        preview.ModulesWithoutErasureProvider.Should().NotContain(Modules);

        AccountErasureReceipt receipt;

        using (var scope = Factory.Services.CreateScope())
        {
            receipt = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().EraseAsync(member.Id);

            // The caller's save, as the sweep makes it after the service returns.
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        receipt.Failures.Should().NotContain(Modules,
            "every provider's erasure runs on PostgreSQL; failures were {0}", string.Join(", ", receipt.Failures));

        foreach (var module in Modules)
        {
            preview.Results.Where(result => result.Module == module).ToList()
                .ShouldMatchErasure(receipt.Results.Where(result => result.Module == module).ToList());
        }

        await Factory.DrainOutboxAsync();

        // CommunityLife: their event is off and says nothing about them, their place went to whoever was
        // waiting, and the organisation only they ran is closed.
        await Factory.ReadAsync(async db =>
        {
            var own = await db.Set<CommunityEvent>().AsNoTracking().SingleAsync(row => row.Id == world.OwnEvent);
            own.Status.Should().Be(EventStatus.Cancelled);
            own.Contact.Should().Be(ContactDetails.Empty);

            (await db.Set<EventRsvp>().CountAsync(row => row.AttendeeUserId == id)).Should().Be(0);
            (await db.Set<EventRsvp>().AsNoTracking()
                    .SingleAsync(row => row.EventId == world.OthersEvent && row.AttendeeUserId == UserId.From(waiting.Id)))
                .Status.Should().Be(RsvpStatus.Going);
            (await db.Set<CommunityEvent>().AsNoTracking().SingleAsync(row => row.Id == world.OthersEvent))
                .Speakers.Should().BeEmpty();

            (await db.Set<OrganizationMembership>().CountAsync(row => row.MemberUserId == id)).Should().Be(0);
            (await db.Set<Organization>().AsNoTracking().SingleAsync(row => row.Id == world.OwnOrganisation))
                .Status.Should().Be(OrganizationStatus.Archived);

            return true;
        });

        // CommunityProgramme: counted out, and its votes counted still; the closed organisation's work called off.
        await Factory.ReadAsync(async db =>
        {
            (await db.Set<CommunityMembership>().CountAsync(row => row.MemberId == id)).Should().Be(0);
            (await db.Set<CommunityAggregate>().AsNoTracking().SingleAsync(row => row.Id == world.Joined))
                .MemberCount.Should().Be(1);
            (await db.Set<CommunityAggregate>().AsNoTracking().SingleAsync(row => row.Id == world.Alone))
                .Status.Should().Be(CommunityStatus.Archived);

            (await db.Set<PollResponse>().CountAsync(row => row.PollId == world.NamedPoll)).Should().Be(1);
            (await db.Set<PollResponse>().CountAsync(row => row.PollId == world.AnonymousPoll)).Should().Be(1);
            (await db.Set<PollResponse>().CountAsync(row => row.VoterUserId == id)).Should().Be(0);
            (await db.Set<CommunityPoll>().AsNoTracking().SingleAsync(row => row.Id == world.NamedPoll))
                .Invitees.Should().NotContain(invitee => invitee.UserId == id);

            (await db.Set<VolunteerOpportunity>().AsNoTracking().SingleAsync(row => row.Id == world.OwnWork))
                .Status.Should().Be(VolunteerOpportunityStatus.Cancelled);
            (await db.Set<VolunteerApplication>().AsNoTracking().SingleAsync(row => row.OpportunityId == world.OwnWork))
                .Status.Should().Be(VolunteerApplicationStatus.Rejected);
            (await db.Set<VolunteerAssignment>().AsNoTracking().SingleAsync(row => row.OpportunityId == world.OthersWork))
                .Should().Match<VolunteerAssignment>(row =>
                    row.Status == VolunteerAssignmentStatus.Cancelled && row.VolunteerUserId == UserId.Empty);

            return true;
        });

        // Providers: their review gone and the rating without it, their team without them, their own closed.
        await Factory.ReadAsync(async db =>
        {
            (await db.Set<ProviderReview>().IgnoreQueryFilters().CountAsync(row => row.ReviewerId == id)).Should().Be(0);

            var others = await db.Set<Provider>().AsNoTracking().AsSplitQuery().SingleAsync(row => row.Id == world.OthersBusiness);
            others.ReviewSummary.TotalReviews.Should().Be(1);
            others.Members.Should().ContainSingle();

            var own = await db.Set<Provider>().AsNoTracking().AsSplitQuery().SingleAsync(row => row.Id == world.OwnBusiness);
            own.Status.Should().Be(ProviderStatus.Closed);
            own.HoldsDetailsOf(id).Should().BeFalse();

            return true;
        });

        // The whole thing again, as a sweep that was interrupted would run it, finds only what is kept.
        using (var scope = Factory.Services.CreateScope())
        {
            var again = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().EraseAsync(member.Id);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

            again.Failures.Should().NotContain(Modules);
            again.Results.Where(result => Modules.Contains(result.Module))
                .Should().OnlyContain(result => result.Outcome == ErasureOutcome.NothingHeld || result.Outcome == ErasureOutcome.Retained);
        }
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record World(
        CommunityEventId OwnEvent,
        CommunityEventId OthersEvent,
        OrganizationId OwnOrganisation,
        CommunityId Joined,
        CommunityId Alone,
        CommunityPollId NamedPoll,
        CommunityPollId AnonymousPoll,
        VolunteerOpportunityId OwnWork,
        VolunteerOpportunityId OthersWork,
        ProviderId OthersBusiness,
        ProviderId OwnBusiness);

    /// <summary>Something of the member's, and something of somebody else's they are in, in each module.</summary>
    private async Task<World> SeedAsync(Person member, Person other, Person waiting)
    {
        // Events: theirs, somebody is coming to; and one of another member's, full, with a queue.
        var ownEvent = await EventAsync(member, capacity: null);
        await RespondAsync(other, ownEvent, "Going");
        var othersEvent = await EventAsync(other, capacity: 1);
        await RespondAsync(member, othersEvent, "Going");
        await RespondAsync(waiting, othersEvent, "Going");
        await WithContextAsync(async db =>
            (await db.Set<CommunityEvent>().SingleAsync(row => row.Id == othersEvent))
                .SetSpeakers([EventSpeaker.Create(Guid.NewGuid(), "Ama Mensah", memberUserId: member.Id)], null)
                .IsSuccess.Should().BeTrue());

        // Organisations: one only they run, with volunteer work somebody has answered; one they belong to.
        var ownOrganisation = await OrganisationAsync(member);
        var ownWork = await WorkAsync(member, ownOrganisation);
        await ApplyAsync(other, ownWork);

        var othersOrganisation = await OrganisationAsync(other);
        await JoinOrganisationAsync(othersOrganisation, other, member);
        var othersWork = await WorkAsync(other, othersOrganisation);
        var application = await ApplyAsync(member, othersWork);
        await DataAsync(await other.Client.PostAsJsonAsync(
            $"{Programme}/volunteer/applications/{application}/decision", new { decision = "approve" }, JsonOptions));
        await DataAsync(await other.Client.PostAsJsonAsync(
            $"{Programme}/volunteer/assignments", new { applicationId = application, shiftId = othersWork.Shift }, JsonOptions));

        // Communities and polls.
        var joined = await CommunityAsync(other, "Joined");
        await DataAsync(await member.Client.PostAsJsonAsync($"{Programme}/{joined.Slug}/membership", new { action = "join" }, JsonOptions));
        var alone = await CommunityAsync(member, "Alone");
        var named = await PollAsync(other, anonymous: false, [member.Id, other.Id]);
        await VoteAsync(member, named);
        var anonymous = await PollAsync(other, anonymous: true);
        await VoteAsync(member, anonymous);

        // Businesses: another member's, reviewed by both and helped by this one; and their own.
        var othersBusiness = await BusinessAsync(other);
        await ReviewAsync(member, othersBusiness, 5);
        await ReviewAsync(waiting, othersBusiness, 3);
        await WithContextAsync(async db =>
            (await db.Set<Provider>().AsSplitQuery().SingleAsync(row => row.Id == othersBusiness))
                .AddMember(ProviderMembershipId.New(), UserId.From(member.Id), ProviderRole.Editor, DateTimeOffset.UtcNow, UserId.From(other.Id))
                .IsSuccess.Should().BeTrue());
        var ownBusiness = await BusinessAsync(member);
        await ReviewAsync(other, ownBusiness, 4);

        await Factory.DrainOutboxAsync();

        return new World(
            ownEvent, othersEvent, OrganizationId.From(ownOrganisation), joined.Id, alone.Id, named, anonymous,
            ownWork.Id, othersWork.Id, othersBusiness, ownBusiness);
    }

    private sealed record Work(VolunteerOpportunityId Id, Guid Shift);

    private sealed record CommunityRef(CommunityId Id, string Slug);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private static async Task<CommunityEventId> EventAsync(Person organiser, int? capacity)
    {
        var starts = DateTimeOffset.UtcNow.AddDays(10);

        var id = (await DataAsync(await organiser.Client.PostAsJsonAsync($"{Life}/events", new
        {
            title = $"Supper club {Guid.NewGuid():N}",
            summary = "Bring a dish.",
            categoryKey = "community-meeting",
            startsAt = starts,
            endsAt = starts.AddHours(3),
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            capacity,
            requiresRsvp = true,
            hostName = "Ama Mensah",
            contact = new { phone = "+447700900456", contactName = "Ama" }
        }, JsonOptions))).GetProperty("eventId").GetGuid();

        await DataAsync(await organiser.Client.PostAsJsonAsync($"{Life}/events/{id}/publish", new { }, JsonOptions));

        return CommunityEventId.From(id);
    }

    private static async Task RespondAsync(Person person, CommunityEventId eventId, string status) =>
        await DataAsync(await person.Client.PutAsJsonAsync(
            $"{Life}/events/{eventId.Value}/rsvp", new { status, partySize = 1 }, JsonOptions));

    private static async Task<Guid> OrganisationAsync(Person owner)
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync($"{Life}/organizations", new
        {
            name = $"Ghana Union {Guid.NewGuid():N}",
            summary = "A body for the PostgreSQL suite.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London"
        }, JsonOptions))).GetProperty("organizationId").GetGuid();

        await DataAsync(await owner.Client.PostAsJsonAsync($"{Life}/organizations/{id}/publish", new { }, JsonOptions));

        return id;
    }

    private static async Task JoinOrganisationAsync(Guid organisation, Person owner, Person invited)
    {
        var membership = (await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Life}/organizations/{organisation}/members/invitations", new { memberUserId = invited.Id, role = "Member" }, JsonOptions)))
            .GetProperty("membershipId").GetGuid();

        await DataAsync(await invited.Client.PostAsJsonAsync(
            $"{Life}/organizations/{organisation}/members/{membership}/decision", new { approve = true }, JsonOptions));
    }

    private static async Task<Work> WorkAsync(Person organiser, Guid organisation)
    {
        var starts = DateTimeOffset.UtcNow.AddDays(14);

        var created = await DataAsync(await organiser.Client.PostAsJsonAsync($"{Programme}/volunteer/opportunities", new
        {
            organizationId = organisation,
            title = "Morning stewards",
            description = "Help us run it.",
            countryCode = "GB",
            cityName = "London",
            startsAt = starts,
            endsAt = starts.AddHours(4),
            capacity = 2,
            shifts = new[] { new { label = "Morning", startsAt = starts, endsAt = starts.AddHours(4), capacity = 2 } },
            publish = true,
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions));

        return new Work(
            VolunteerOpportunityId.From(created.GetProperty("opportunityId").GetGuid()),
            created.GetProperty("shifts")[0].GetProperty("shiftId").GetGuid());
    }

    private static async Task<Guid> ApplyAsync(Person volunteer, Work work) =>
        (await DataAsync(await volunteer.Client.PostAsJsonAsync(
            $"{Programme}/volunteer/opportunities/{work.Id.Value}/applications",
            new
            {
                shiftId = work.Shift,
                answers = new Dictionary<string, string> { ["Why?"] = "I want to help." },
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions))).GetProperty("applicationId").GetGuid();

    private async Task<CommunityRef> CommunityAsync(Person owner, string name)
    {
        var id = CommunityId.From((await DataAsync(await owner.Client.PostAsJsonAsync(Programme, new
        {
            name = $"{name} {Guid.NewGuid():N}",
            type = "NationalDiaspora",
            visibility = "Public",
            originCountryCode = "NG"
        }, JsonOptions))).GetProperty("communityId").GetGuid());

        var slug = string.Empty;

        await WithContextAsync(async db =>
        {
            var community = await db.Set<CommunityAggregate>().SingleAsync(row => row.Id == id);
            community.Open().IsSuccess.Should().BeTrue();
            slug = community.Slug.Value;
        });

        return new CommunityRef(id, slug);
    }

    private static async Task<CommunityPollId> PollAsync(Person creator, bool anonymous, Guid[]? invitees = null) =>
        CommunityPollId.From((await DataAsync(await creator.Client.PostAsJsonAsync($"{Programme}/polls", new
        {
            question = "Move the meeting?",
            votingType = "SingleChoice",
            audience = invitees is null ? "Public" : "Invited",
            inviteeUserIds = invitees,
            options = new[] { new { label = "Yes" }, new { label = "No" } },
            isAnonymous = anonymous,
            showResultsBeforeClose = true,
            publish = true
        }, JsonOptions))).GetProperty("pollId").GetGuid());

    private async Task VoteAsync(Person voter, CommunityPollId poll)
    {
        var option = await Factory.ReadAsync(async db =>
            (await db.Set<CommunityPoll>().AsNoTracking().SingleAsync(row => row.Id == poll)).Options[0].Id.Value);

        await DataAsync(await voter.Client.PostAsJsonAsync(
            $"{Programme}/polls/{poll.Value}/responses",
            new { selectedOptionIds = new[] { option }, idempotencyKey = Guid.NewGuid().ToString("N") },
            JsonOptions));
    }

    private static async Task<ProviderId> BusinessAsync(Person owner)
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync(Directory, new
        {
            name = $"Mama Efua's Kitchen {Guid.NewGuid():N}",
            providerType = "Business",
            category = "Restaurants",
            cityName = "London",
            countryCode = "GB",
            addressLine = "14 Rye Lane",
            phone = "+447700900456"
        }, JsonOptions))).GetProperty("providerId").GetGuid();

        await DataAsync(await owner.Client.PutAsJsonAsync($"{Directory}/{id}/status", new { status = "Active" }, JsonOptions));

        return ProviderId.From(id);
    }

    private static async Task ReviewAsync(Person reviewer, ProviderId business, int rating) =>
        await DataAsync(await reviewer.Client.PostAsJsonAsync(
            $"{Directory}/{business.Value}/reviews", new { rating, body = "Fine food." }, JsonOptions));

    private async Task WithContextAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
