using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>An event is announced when anybody can start to find it, and at no other change.</summary>
public sealed class EventVisibilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(EventVisibility.Unlisted)]
    [InlineData(EventVisibility.MembersOnly)]
    public void Opening_one_to_everybody_announces_it_but_not_as_a_new_one(EventVisibility from)
    {
        var communityEvent = Draft();
        Show(communityEvent, from);
        Publish(communityEvent);

        Show(communityEvent, EventVisibility.Public, Now.AddDays(1));

        Announced(communityEvent).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { IsFirstPublication = false, PublishedAt = Now.AddDays(1) });
        communityEvent.FirstPublishedAt.Should().Be(Now);
    }

    [Theory]
    [InlineData(EventVisibility.Unlisted)]
    [InlineData(EventVisibility.MembersOnly)]
    [InlineData(EventVisibility.Private)]
    public void Closing_one_is_only_an_edit(EventVisibility to)
    {
        var communityEvent = Draft();
        Publish(communityEvent);

        Show(communityEvent, to);

        communityEvent.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<CommunityEventUpdatedDomainEvent>();
    }

    /// <summary>One is announced when it is published, and the other when staff put it back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_draft_and_one_that_staff_have_hidden_are_not_announced(bool isHidden)
    {
        var communityEvent = Draft();

        if (isHidden)
        {
            Show(communityEvent, EventVisibility.Unlisted);
            Publish(communityEvent);
            communityEvent.Hide("Reported.", moderatorId: null, Now);
        }

        Show(communityEvent, EventVisibility.Public);

        Announced(communityEvent).Should().BeEmpty();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static void Show(
        CommunityEvent communityEvent, EventVisibility visibility, DateTimeOffset? at = null) =>
        communityEvent.SetVisibility(visibility, baseRevision: null, at ?? Now).IsSuccess.Should().BeTrue();

    /// <summary>Publishes it, and forgets what was said until then.</summary>
    private static void Publish(CommunityEvent communityEvent)
    {
        communityEvent.Publish(Now).IsSuccess.Should().BeTrue();
        communityEvent.ClearDomainEvents();
    }

    private static IEnumerable<CommunityEventPublishedDomainEvent> Announced(CommunityEvent communityEvent) =>
        communityEvent.DomainEvents.OfType<CommunityEventPublishedDomainEvent>();

    /// <summary>An organization's, because only one of those can be kept for its members.</summary>
    private static CommunityEvent Draft() =>
        CommunityEvent.Draft(
            CommunityEventId.New(),
            OrganizationId.From(Guid.NewGuid()),
            UserId.From(Guid.NewGuid()),
            CommunityLifeTitle.Create("Tuesday Meetup").Value,
            CommunityLifeSlug.FromText("tuesday-meetup"),
            CommunityLifeDescription.Create("A weekly gathering.", null).Value,
            "community-meeting",
            EventSchedule.Create(Now.AddDays(14), Now.AddDays(14).AddHours(2), "Europe/London").Value,
            CommunityLifeLocationContext.Create("GB", null, "London").Value,
            EventVenue.Create(name: "Community Hall").Value,
            EventAttendanceMode.InPerson,
            Now).Value;
}
