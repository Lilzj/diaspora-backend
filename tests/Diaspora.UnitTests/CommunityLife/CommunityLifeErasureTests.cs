using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Analytics;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.CommunityLife.Options;
using Diaspora.Modules.CommunityLife.Persistence;
using Diaspora.Modules.CommunityLife.Persistence.Repositories;
using Diaspora.Persistence;
using Diaspora.Persistence.Modules;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// What events and organisations say once somebody in them has gone, how a cancelled event's places are given
/// back, and which organisations nobody is left to run — 22 Dec 2026, PR 4b. The queries are asked of a real
/// database, because each of them is a rule about which rows come back.
/// </summary>
public sealed class CommunityLifeErasureTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<IDatabaseContributor> Contributors = [new CommunityLifeDatabaseContributor()];

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<DiasporaDbContext> _options;
    private readonly UserId _member = UserId.New();

    public CommunityLifeErasureTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<DiasporaDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IModelCacheKeyFactory, CommunityLifeModelCacheKeyFactory>()
            .Options;

        using var context = NewContext();
        context.Database.EnsureCreated();
    }

    // ── What an event says ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// A finished event holds a phone number as surely as a coming one, and an edit is refused on it. So the
    /// erasure has a way of its own, and an edit opened before it cannot put the number back.
    /// </summary>
    [Theory]
    [InlineData(EventStatus.Draft)]
    [InlineData(EventStatus.Published)]
    [InlineData(EventStatus.Cancelled)]
    [InlineData(EventStatus.Completed)]
    [InlineData(EventStatus.Archived)]
    public void An_event_forgets_its_host_in_any_state_and_tells_nobody(EventStatus status)
    {
        var communityEvent = Event();
        communityEvent.UpdateContent(null, _member, contact: Contact(), hostName: "Ama Mensah").IsSuccess.Should().BeTrue();
        MoveTo(communityEvent, status);
        communityEvent.ClearDomainEvents();
        var revision = communityEvent.Revision;

        communityEvent.ForgetHost().Should().BeTrue();

        communityEvent.Contact.Should().Be(ContactDetails.Empty);
        communityEvent.HostName.Should().BeNull();
        communityEvent.Venue.Should().Be(EventVenue.Create(name: "Community Hall").Value, "what the place is called, and not where it is");
        communityEvent.Status.Should().Be(status);
        communityEvent.Revision.Should().BeGreaterThan(revision);
        communityEvent.DomainEvents.Should().BeEmpty();

        communityEvent.ForgetHost().Should().BeFalse("there is nothing left to clear");
    }

    /// <summary>An address on its own is enough: plenty of these are somebody's front room.</summary>
    [Theory]
    [InlineData("14 Rye Lane", null, null)]
    [InlineData(null, "SE15 4ST", null)]
    [InlineData(null, null, "https://meet.example/efua")]
    public void An_event_that_only_says_where_still_has_a_host_to_forget(string? address, string? postalCode, string? link)
    {
        var communityEvent = Event(venue: EventVenue.Create(
            name: "Ama's", addressLine1: address, postalCode: postalCode, onlineUrl: link).Value);

        communityEvent.HoldsHost.Should().BeTrue();
        communityEvent.ForgetHost().Should().BeTrue();
        communityEvent.HoldsHost.Should().BeFalse();
    }

    [Fact]
    public void A_series_forgets_its_host_after_it_was_called_off()
    {
        var series = EventSeries.Draft(
            EventSeriesId.New(), organizationId: null, _member,
            CommunityLifeTitle.Create("Tuesday Meetup").Value, CommunityLifeSlug.FromText("tuesday-meetup"),
            CommunityLifeDescription.Create("A weekly gathering.", null).Value, "community-meeting",
            RecurrenceRule.Create(RecurrenceFrequency.Weekly, 1).Value,
            SeriesSchedule.Create(new DateOnly(2027, 1, 5), new TimeOnly(19, 0), 120, "Europe/London").Value,
            CommunityLifeLocationContext.Create("GB", null, "London").Value,
            EventVenue.Create(name: "Community Hall", addressLine1: "14 Rye Lane").Value, EventAttendanceMode.InPerson, Now).Value;
        series.UpdateContent(null, contact: Contact(), hostName: "Ama Mensah").IsSuccess.Should().BeTrue();
        series.Cancel(Now, cancelledBy: null, reason: null).IsSuccess.Should().BeTrue();
        series.ClearDomainEvents();

        series.ForgetHost().Should().BeTrue();

        series.Contact.Should().Be(ContactDetails.Empty);
        series.HostName.Should().BeNull();
        series.Venue.SaysWhere.Should().BeFalse();
        series.DomainEvents.Should().BeEmpty();
    }

    /// <summary>The programme names its speakers in text, and two people can have one name.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Taking_a_speaker_off_the_bill_leaves_a_namesakes_session_alone(bool hasNamesake)
    {
        var communityEvent = Event();
        List<EventSpeaker> billed =
        [
            EventSpeaker.Create(Guid.NewGuid(), "Ama Mensah", memberUserId: _member.Value),
            EventSpeaker.Create(Guid.NewGuid(), hasNamesake ? "Ama Mensah" : "Kofi Boateng", memberUserId: Guid.NewGuid())
        ];
        communityEvent.SetSpeakers(billed, null).IsSuccess.Should().BeTrue();
        communityEvent.SetAgenda([EventAgendaItem.Create(Guid.NewGuid(), "Welcome", speakerName: "Ama Mensah")], null)
            .IsSuccess.Should().BeTrue();

        communityEvent.ForgetMember(_member).Should().Be(1);

        communityEvent.Speakers.Should().ContainSingle().Which.MemberUserId.Should().NotBe(_member.Value);
        communityEvent.AgendaItems.Should().ContainSingle().Which.SpeakerName.Should().Be(hasNamesake ? "Ama Mensah" : null);
        communityEvent.ForgetMember(_member).Should().Be(0);
    }

    [Fact]
    public void An_archived_organisation_forgets_how_to_reach_it_and_who_led_it()
    {
        var organization = Organization(_member);
        organization.UpdateContent(null, _member, contact: Contact()).IsSuccess.Should().BeTrue();
        organization.SetCoordinates(51.47, -0.07).IsSuccess.Should().BeTrue();
        organization.SetLeaders(
            [
                OrganizationLeader.Create(Guid.NewGuid(), "Ama Mensah", "Chair", _member.Value),
                OrganizationLeader.Create(Guid.NewGuid(), "Kofi Boateng", "Treasurer", Guid.NewGuid())
            ], null).IsSuccess.Should().BeTrue();
        organization.Publish(Now).IsSuccess.Should().BeTrue();
        organization.Archive(Now, null, null).IsSuccess.Should().BeTrue();
        organization.ClearDomainEvents();

        organization.ForgetContact().Should().BeTrue();
        organization.ForgetMember(_member).Should().Be(1);

        organization.Contact.Should().Be(ContactDetails.Empty);
        organization.Latitude.Should().BeNull();
        organization.Longitude.Should().BeNull();
        organization.Leaders.Should().ContainSingle().Which.Name.Should().Be("Kofi Boateng");
        organization.DomainEvents.Should().BeEmpty();
        organization.ForgetContact().Should().BeFalse();
    }

    /// <summary>A check that was refused leaves a sentence about whoever ran it, on a page with nothing else to clear.</summary>
    [Fact]
    public void An_archived_organisation_forgets_what_a_reviewer_wrote_about_it()
    {
        var verification = Guid.NewGuid();
        var organization = Organization(_member);
        organization.ForgetContact();
        organization.HoldsContact.Should().BeFalse();
        organization.SubmitForVerification(verification, _member, Now).IsSuccess.Should().BeTrue();
        organization.ApplyVerificationOutcome(
            OrganizationVerificationState.Rejected, verification, badge: null, "The certificate has been altered.", Now);

        organization.HoldsContact.Should().BeTrue();
        organization.ForgetContact().Should().BeTrue();

        organization.TrustMark.Should().Be(CommunityLifeTrustMark.Unverified, "the case goes too, so a late answer finds nothing");
        organization.ForgetContact().Should().BeFalse("the next run has nothing left to do");
    }

    // ── Giving places back ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Only_a_response_that_can_still_be_ended_is_releasable()
    {
        RsvpStatusTransitions.Releasable.Should()
            .BeEquivalentTo([RsvpStatus.Interested, RsvpStatus.Going, RsvpStatus.Waitlisted]);
    }

    /// <summary>
    /// A check-in can only become an attendance. Read with the live ones, a full page of them came back every
    /// time, released nobody, and whoever was behind that page kept a place at an event that was off.
    /// </summary>
    [Fact]
    public async Task A_page_full_of_people_already_inside_does_not_keep_the_rest_waiting()
    {
        var eventId = CommunityEventId.New();

        await using (var seed = NewContext())
        {
            // A page is two hundred.
            for (var index = 0; index < 200; index++)
            {
                var inside = Response(eventId, UserId.New(), RsvpStatus.Going, Now.AddDays(-2));
                inside.CheckIn(CheckInMethod.Manual, Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
                seed.Add(inside);
            }

            seed.Add(Response(eventId, _member, RsvpStatus.Going, Now.AddDays(-1)));
            await seed.SaveChangesAsync();
        }

        await using var context = NewContext();
        var service = new EventCancellationService(
            new CommunityEventRepository(context, new FakeLeavingMembers()),
            new EventRsvpRepository(context),
            Guids());
        var released = 0;

        for (var pages = 0; pages < 5; pages++)
        {
            var page = await service.ReleaseNextAsync(eventId, Now);
            await context.SaveChangesAsync();

            if (page == 0)
            {
                break;
            }

            released += page;
        }

        released.Should().Be(1);
        (await context.Set<EventRsvp>().AsNoTracking().SingleAsync(row => row.AttendeeUserId == _member))
            .Status.Should().Be(RsvpStatus.Cancelled);
        (await context.Set<EventRsvp>().AsNoTracking().CountAsync(row => row.Status == RsvpStatus.CheckedIn)).Should().Be(200);
    }

    /// <summary>
    /// "You are off the waiting list" is good news for a dinner still to come, and the platform's mistake for
    /// last week's. Where waiting lists are turned off, nobody is let in from one.
    /// </summary>
    [Theory]
    [InlineData(2, false, true, true)]
    [InlineData(-2, false, true, false)]
    [InlineData(2, true, true, false)]
    [InlineData(2, false, false, false)]
    public async Task A_place_given_up_goes_to_the_next_in_line_only_while_there_is_an_event(
        int daysAway, bool calledOff, bool waitingLists, bool promoted)
    {
        var communityEvent = Event(startsAt: Now.AddDays(daysAway));
        communityEvent.SetCapacity(1, null).IsSuccess.Should().BeTrue();
        communityEvent.Publish(Now.AddDays(-10)).IsSuccess.Should().BeTrue();

        if (calledOff)
        {
            communityEvent.Cancel(Now, null, null).IsSuccess.Should().BeTrue();
        }

        var leaving = Response(communityEvent.Id, _member, RsvpStatus.Going, Now.AddDays(-5));
        var waiting = Response(communityEvent.Id, UserId.New(), RsvpStatus.Waitlisted, Now.AddDays(-4));

        var events = Substitute.For<ICommunityEventRepository>();
        events.GetAsync(communityEvent.Id, Arg.Any<CancellationToken>()).Returns(communityEvent);
        var responses = Substitute.For<IEventRsvpRepository>();
        responses.FindWaitlistAsync(communityEvent.Id, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([waiting]);

        var service = new RsvpWithdrawalService(
            events, responses, Substitute.For<IEventAnalyticsRepository>(),
            new WaitlistPromotionService(
                responses, Microsoft.Extensions.Options.Options.Create(new CommunityLifeOptions { EnableWaitlist = waitingLists }), Guids()),
            Guids());

        (await service.WithdrawAsync(leaving, reason: null, Now)).IsSuccess.Should().BeTrue();

        leaving.Status.Should().Be(RsvpStatus.Cancelled);
        waiting.Status.Should().Be(promoted ? RsvpStatus.Going : RsvpStatus.Waitlisted);
    }

    // ── Who is left ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// CommunityProgramme asks this for the preview, while the member's memberships are there, and again for
    /// the erasure, when CommunityLife has deleted them. Both have to be told the same.
    /// </summary>
    [Fact]
    public async Task The_organisations_nobody_is_left_to_run_are_the_same_before_and_after_the_member_leaves()
    {
        var alone = Organization(_member);
        var withMember = Organization(_member);
        var withOwner = Organization(_member);
        var closed = Organization(_member);
        closed.Publish(Now).IsSuccess.Should().BeTrue();
        closed.Archive(Now, null, null).IsSuccess.Should().BeTrue();
        var handedOver = Organization(_member);
        var inherited = Organization(UserId.New());
        var unrelated = Organization(UserId.New());
        var forgotten = Organization(UserId.New());
        forgotten.MarkDeleted(Now, userId: null);

        await using (var seed = NewContext())
        {
            seed.AddRange(alone, withMember, withOwner, closed, handedOver, inherited, unrelated, forgotten);

            foreach (var owned in new[] { alone, withMember, withOwner, closed, inherited })
            {
                seed.Add(Membership(owned.Id, _member, MembershipRole.Owner));
            }

            seed.Add(Membership(withMember.Id, UserId.New(), MembershipRole.Member));
            seed.Add(Membership(withOwner.Id, UserId.New(), MembershipRole.Owner));
            seed.Add(Membership(closed.Id, UserId.New(), MembershipRole.Member));
            seed.Add(Membership(handedOver.Id, UserId.New(), MembershipRole.Owner));
            seed.Add(Membership(unrelated.Id, UserId.New(), MembershipRole.Owner));
            await seed.SaveChangesAsync();
        }

        // The ones their work was posted for: another body's, one deleted since, and the one they took over.
        OrganizationId[] asked = [unrelated.Id, forgotten.Id, inherited.Id];
        OrganizationId[] expected = [alone.Id, closed.Id, inherited.Id, forgotten.Id];

        (await LeftWithNobodyAsync(asked)).Should().BeEquivalentTo(expected);

        await using (var erased = NewContext())
        {
            erased.RemoveRange(await erased.Set<OrganizationMembership>().Where(row => row.MemberUserId == _member).ToListAsync());
            await erased.SaveChangesAsync();
        }

        (await LeftWithNobodyAsync(asked)).Should().BeEquivalentTo(expected);
    }

    public void Dispose()
    {
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private async Task<IReadOnlyList<OrganizationId>> LeftWithNobodyAsync(OrganizationId[] among)
    {
        await using var context = NewContext();

        return await new OrganizationRepository(context, new FakeLeavingMembers())
            .FindLeftWithNobodyAsync(_member, among);
    }

    private DiasporaDbContext NewContext() =>
        new(_options, FakeCurrentUser.Authenticated(UserId.New()), new FakeClock(Now), eventDispatcher: null, Contributors);

    private static IGuidGenerator Guids()
    {
        var guids = Substitute.For<IGuidGenerator>();
        guids.NewSequentialGuid().Returns(_ => Guid.NewGuid());

        return guids;
    }

    private static ContactDetails Contact() =>
        ContactDetails.Create(phone: "+447700900456", contactName: "Ama").Value;

    private CommunityEvent Event(DateTimeOffset? startsAt = null, EventVenue? venue = null)
    {
        var starts = startsAt ?? Now.AddDays(7);

        return CommunityEvent.Draft(
            CommunityEventId.New(), organizationId: null, _member,
            CommunityLifeTitle.Create("Supper club").Value, CommunityLifeSlug.FromText($"supper-{Guid.NewGuid():N}"),
            CommunityLifeDescription.Create("Bring a dish.", null).Value, "community-meeting",
            EventSchedule.Create(starts, starts.AddHours(2), "Europe/London").Value,
            CommunityLifeLocationContext.Create("GB", null, "London").Value,
            venue ?? EventVenue.Create(
                name: "Community Hall", addressLine1: "14 Rye Lane", latitude: 51.47, longitude: -0.07).Value,
            EventAttendanceMode.InPerson, Now.AddDays(-20)).Value;
    }

    private static void MoveTo(CommunityEvent communityEvent, EventStatus status)
    {
        if (status == EventStatus.Draft)
        {
            return;
        }

        communityEvent.Publish(Now).IsSuccess.Should().BeTrue();

        var moved = status switch
        {
            EventStatus.Cancelled => communityEvent.Cancel(Now, null, null),
            EventStatus.Completed => communityEvent.Complete(Now.AddDays(8)),
            EventStatus.Archived => communityEvent.Archive(Now, null, null),
            _ => null
        };

        moved?.IsSuccess.Should().BeTrue();
    }

    private static Organization Organization(UserId createdBy) =>
        Modules.CommunityLife.Domain.Organizations.Organization.Draft(
            OrganizationId.New(), createdBy, OrganizationName.Create($"Ghana Union {Guid.NewGuid():N}").Value,
            CommunityLifeSlug.FromText($"ghana-union-{Guid.NewGuid():N}"),
            CommunityLifeDescription.Create("A body in south London.", null).Value, "cultural-association",
            CommunityLifeLocationContext.Create("GB", null, "London").Value, Now).Value;

    private static OrganizationMembership Membership(OrganizationId organization, UserId member, MembershipRole role) =>
        OrganizationMembership.Open(
            OrganizationMembershipId.New(), organization, member, MembershipStatus.Active, role, Guid.NewGuid(), Now).Value;

    private static EventRsvp Response(CommunityEventId eventId, UserId attendee, RsvpStatus status, DateTimeOffset at) =>
        EventRsvp.Respond(EventRsvpId.New(), eventId, null, attendee, status, 1, Guid.NewGuid(), at).Value;
}
