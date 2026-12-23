using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// Which files are on the page of an event or an organization (23 Dec 2026). Every page here is public and nobody is
/// signed in, so only that decides. Who may open the page is asked over HTTP, in <c>PagePicturesTests</c>.
/// </summary>
public sealed class CommunityLifeMediaPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _file = Guid.NewGuid();

    /// <summary>What was sent in to be checked is the only thing the page leaves out.</summary>
    public static TheoryData<CommunityLifeMediaRole, bool> Roles
    {
        get
        {
            var roles = new TheoryData<CommunityLifeMediaRole, bool>();

            foreach (var role in Enum.GetValues<CommunityLifeMediaRole>())
            {
                roles.Add(role, role != CommunityLifeMediaRole.VerificationEvidence);
            }

            return roles;
        }
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task What_an_event_shows_opens_with_it(CommunityLifeMediaRole role, bool opens)
    {
        var communityEvent = Event();
        communityEvent.AttachMedia(_file, role, null, Now).IsSuccess.Should().BeTrue();

        (await OpensAsync(communityEvent, _file)).Should().Be(opens);
    }

    [Fact]
    public async Task The_photo_of_a_speaker_opens_with_the_event()
    {
        var communityEvent = Event();
        communityEvent.SetSpeakers(
            [EventSpeaker.Create(Guid.NewGuid(), "Ama Mensah", photoMediaId: _file)], baseRevision: null)
            .IsSuccess.Should().BeTrue();

        (await OpensAsync(communityEvent, _file)).Should().BeTrue();
        (await OpensAsync(communityEvent, Guid.NewGuid())).Should().BeFalse("the event does not show that one");
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task What_an_organization_shows_opens_with_it(CommunityLifeMediaRole role, bool opens)
    {
        var organization = Organization();
        organization.AttachMedia(_file, role, null, Now).IsSuccess.Should().BeTrue();

        (await OpensAsync(organization, _file)).Should().Be(opens);
    }

    [Fact]
    public async Task The_photo_of_a_leader_opens_with_the_organization()
    {
        var organization = Organization();
        organization.SetLeaders(
            [OrganizationLeader.Create(Guid.NewGuid(), "Ama Mensah", photoMediaId: _file)], baseRevision: null)
            .IsSuccess.Should().BeTrue();

        (await OpensAsync(organization, _file)).Should().BeTrue();
        (await OpensAsync(organization, Guid.NewGuid())).Should().BeFalse("the page does not show that one");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static async Task<bool> OpensAsync(CommunityEvent communityEvent, Guid file)
    {
        if (communityEvent.Status == EventStatus.Draft)
        {
            communityEvent.Publish(Now).IsSuccess.Should().BeTrue();
        }

        var events = Substitute.For<ICommunityEventSearch>();
        events.FindManyAsync(
                Arg.Is<IReadOnlyCollection<CommunityEventId>>(ids => ids.Single() == communityEvent.Id),
                Arg.Any<CancellationToken>())
            .Returns([communityEvent]);

        return await OpensAsync(
            new CommunityEventMediaPolicy(events, Authorization()), communityEvent.Id.Value, file);
    }

    private static async Task<bool> OpensAsync(Organization organization, Guid file)
    {
        if (organization.Status == OrganizationStatus.Draft)
        {
            organization.Publish(Now).IsSuccess.Should().BeTrue();
        }

        var organizations = Substitute.For<IOrganizationSearch>();
        organizations.FindManyAsync(
                Arg.Is<IReadOnlyCollection<OrganizationId>>(ids => ids.Single() == organization.Id),
                Arg.Any<CancellationToken>())
            .Returns([organization]);

        return await OpensAsync(
            new OrganizationMediaPolicy(organizations, Authorization()), organization.Id.Value, file);
    }

    private static async Task<bool> OpensAsync(PageMediaPolicy policy, Guid page, Guid file) =>
        (await policy.EvaluateAsync(new MediaAccessRequest
        {
            Caller = null,
            MediaId = MediaId.From(file),
            OwnerType = policy.OwnerType,
            OwnerId = page,
            Role = MediaReferenceRoles.Gallery,
            RequestedLevel = MediaAccessLevel.Read,
            UploadedBy = UserId.New()
        })).Allowed is true;

    private static CommunityLifeAuthorizationService Authorization()
    {
        var memberships = Substitute.For<IOrganizationMembershipRepository>();
        memberships.FindClosingAsync(Arg.Any<IReadOnlyCollection<OrganizationId>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<OrganizationId>());

        return new CommunityLifeAuthorizationService(
            Substitute.For<ICurrentUser>(), memberships, Substitute.For<IEventRsvpRepository>(), new FakeLeavingMembers());
    }

    private static CommunityEvent Event() =>
        CommunityEvent.Draft(
            CommunityEventId.New(), organizationId: null, UserId.New(),
            CommunityLifeTitle.Create("Supper club").Value, CommunityLifeSlug.FromText("supper-club"),
            CommunityLifeDescription.Create("Bring a dish.", null).Value, "community-meeting",
            EventSchedule.Create(Now.AddDays(7), Now.AddDays(7).AddHours(2), "Europe/London").Value,
            CommunityLifeLocationContext.Create("GB", null, "London").Value,
            EventVenue.Create(name: "Community Hall", addressLine1: "14 Rye Lane").Value,
            EventAttendanceMode.InPerson, Now).Value;

    private static Organization Organization() =>
        Modules.CommunityLife.Domain.Organizations.Organization.Draft(
            OrganizationId.New(), UserId.New(), OrganizationName.Create("Ghana Union").Value,
            CommunityLifeSlug.FromText("ghana-union"),
            CommunityLifeDescription.Create("A body in south London.", null).Value, "cultural-association",
            CommunityLifeLocationContext.Create("GB", null, "London").Value, Now).Value;
}
