using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>Who can find an organization, and who is told when that changes — 22 Dec 2026.</summary>
public sealed class OrganizationVisibilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    // ── Publishing ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Publishing_opens_it_to_everybody_unless_told_otherwise()
    {
        var organization = Draft();

        organization.Publish(Now).IsSuccess.Should().BeTrue();

        organization.Visibility.Should().Be(OrganizationVisibility.Public);
        Published(organization).Should().ContainSingle().Which.IsFirstPublication.Should().BeTrue();
    }

    [Theory]
    [InlineData(OrganizationVisibility.Private)]
    [InlineData(OrganizationVisibility.Unlisted)]
    public void One_that_people_cannot_find_is_published_without_a_word(OrganizationVisibility visibility)
    {
        var organization = Draft();

        organization.Publish(Now, visibility: visibility).IsSuccess.Should().BeTrue();

        organization.Status.Should().Be(OrganizationStatus.Published);
        organization.Visibility.Should().Be(visibility);
        organization.PublishedAt.Should().Be(Now);
        organization.FirstPublishedAt.Should().BeNull("nobody has been able to find it yet");
        Published(organization).Should().BeEmpty();
        organization.AcceptsMembership.Should().BeTrue("that is what a private organization is for");
    }

    /// <summary>A country's count of organizations goes up by one on the first publication.</summary>
    [Fact]
    public void Opening_a_private_one_is_the_first_time_it_is_published()
    {
        var organization = Draft();
        organization.Publish(Now, visibility: OrganizationVisibility.Private);

        Show(organization, OrganizationVisibility.Public, Now.AddDays(3));

        organization.FirstPublishedAt.Should().Be(Now.AddDays(3));
        Published(organization).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { IsFirstPublication = true, PublishedAt = Now.AddDays(3) });
    }

    // ── Changing it ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Closing_it_says_so_and_opening_it_again_is_not_its_first_time()
    {
        var organization = Draft();
        organization.Publish(Now);

        Show(organization, OrganizationVisibility.Private, Now.AddDays(1));

        Withdrawn(organization).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { CurrentVisibility = OrganizationVisibility.Private, WithdrawnAt = Now.AddDays(1) });

        Show(organization, OrganizationVisibility.Public, Now.AddDays(2));

        organization.FirstPublishedAt.Should().Be(Now);
        Published(organization).Select(published => published.IsFirstPublication).Should().Equal(true, false);
        Withdrawn(organization).Should().ContainSingle();
    }

    /// <summary>
    /// Neither of these moves it in or out of what people can find, so nobody who keeps a copy is told.
    /// </summary>
    [Theory]
    [InlineData(OrganizationVisibility.Public, OrganizationVisibility.MembersOnly)]
    [InlineData(OrganizationVisibility.Private, OrganizationVisibility.Unlisted)]
    public void A_change_that_nobody_would_notice_is_not_announced(
        OrganizationVisibility from, OrganizationVisibility to)
    {
        var organization = Draft();
        organization.Publish(Now, visibility: from);
        var published = Published(organization).Count();

        Show(organization, to, Now.AddDays(1));

        organization.Visibility.Should().Be(to);
        Published(organization).Should().HaveCount(published);
        Withdrawn(organization).Should().BeEmpty();
    }

    [Fact]
    public void A_draft_has_nothing_to_announce()
    {
        var organization = Draft();

        Show(organization, OrganizationVisibility.Public, Now);

        Published(organization).Should().BeEmpty();
        Withdrawn(organization).Should().BeEmpty();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static void Show(Organization organization, OrganizationVisibility visibility, DateTimeOffset at) =>
        organization.SetVisibility(visibility, baseRevision: null, at).IsSuccess.Should().BeTrue();

    private static IEnumerable<OrganizationPublishedDomainEvent> Published(Organization organization) =>
        organization.DomainEvents.OfType<OrganizationPublishedDomainEvent>();

    private static IEnumerable<OrganizationWithdrawnDomainEvent> Withdrawn(Organization organization) =>
        organization.DomainEvents.OfType<OrganizationWithdrawnDomainEvent>();

    private static Organization Draft() =>
        Organization.Draft(
            OrganizationId.From(Guid.NewGuid()),
            UserId.From(Guid.NewGuid()),
            OrganizationName.Create("Yaba Nigerian Association").Value,
            CommunityLifeSlug.Create("yaba-nigerian-association").Value,
            CommunityLifeDescription.Create("A community body.").Value,
            "place-of-worship",
            CommunityLifeLocationContext.Create("NG", null, "Lagos").Value,
            Now).Value;
}
