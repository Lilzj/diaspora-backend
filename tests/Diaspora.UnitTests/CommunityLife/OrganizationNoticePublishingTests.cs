using System.Text.Json;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Modules.CommunityLife.Application.EventHandlers;
using Diaspora.Modules.CommunityLife.Domain.Catalog;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Platform.Messaging;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// Who hears that somebody asked to join an organization, was declined, was invited or was given a
/// bigger role, and what each of them is sent — 22 Dec 2026. Until then nobody heard of any of it.
/// <para>
/// The aggregate raises the events here, as it does in the application, so nothing below describes a
/// step a membership cannot take.
/// </para>
/// </summary>
public sealed class OrganizationNoticePublishingTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly Organization _organization = Draft();
    private readonly List<(Guid UserId, MembershipRole Role)> _people = [];
    private readonly List<IIntegrationEvent> _published = [];
    private readonly ServiceProvider _services;

    private OrganizationMembership? _membership;
    private int _waiting = 1;

    public OrganizationNoticePublishingTests()
    {
        _organization.Publish(Now).IsSuccess.Should().BeTrue();

        var publisher = Substitute.For<IIntegrationEventPublisher>();
        publisher.PublishAsync(Arg.Do<IIntegrationEvent>(_published.Add), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var organizations = Substitute.For<IOrganizationRepository>();
        organizations.GetAsync(_organization.Id, Arg.Any<CancellationToken>()).Returns(_organization);

        var memberships = Substitute.For<IOrganizationMembershipRepository>();
        memberships.GetAsync(default!, default).ReturnsForAnyArgs(_ => _membership);
        memberships.CountByStatusAsync(default!, default).ReturnsForAnyArgs(_ =>
            new Dictionary<MembershipStatus, int>
            {
                [MembershipStatus.Active] = 40,
                [MembershipStatus.Requested] = _waiting,

                // An invitation waits for the person invited, not for whoever runs the place.
                [MembershipStatus.Invited] = 7
            });

        var audience = Substitute.For<IOrganizationMembershipAudience>();
        audience.ListByRoleAsync(default!, default, default).ReturnsForAnyArgs(call =>
            _people.Where(person => person.Role >= call.ArgAt<MembershipRole>(1))
                .Select(person => person.UserId)
                .ToList());

        // Resolved rather than built by hand, so a dependency added to the relay is not this test's
        // business.
        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(publisher)
            .AddSingleton(organizations)
            .AddSingleton(memberships)
            .AddSingleton(audience)
            .AddSingleton(Substitute.For<ICommunityEventRepository>())
            .AddSingleton(Substitute.For<IEventSeriesRepository>())
            .AddSingleton(Substitute.For<IEventCategoryRepository>())
            .AddTransient<CommunityLifeIntegrationEventRelay>()
            .AddTransient<OrganizationMembershipNoticeEventHandler>()
            .AddTransient<OrganizationRoleNoticeEventHandler>()
            .BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    // ── Asking to join ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_request_is_told_to_everybody_who_can_answer_it_and_names_nobody()
    {
        var owner = Somebody(MembershipRole.Owner);
        var administrator = Somebody(MembershipRole.Administrator);

        // Looks after what people post. Who is let in is for the two above.
        Somebody(MembershipRole.Moderator);

        var applicant = UserId.New();

        var told = await TellAsync<OrganizationRequestWaitingIntegrationEvent>(
            Opened(MembershipStatus.Requested, person: applicant, message: "My mother was a member."));

        told.Select(notice => notice.RecipientUserId).Should().Equal(owner, administrator);
        told.Should().OnlyContain(notice =>
            notice.OrganizationId == _organization.Id.Value
            && notice.OrganizationName == "Yaba Nigerian Association"
            && notice.WaitingCount == 1
            && notice.IsFirst
            && notice.RequestedAt == Now);

        // The organization's own list says who and why. This leaves the module.
        told.Select(notice => JsonSerializer.Serialize(notice)).Should().OnlyContain(text =>
            !text.Contains(applicant.Value.ToString(), StringComparison.OrdinalIgnoreCase)
            && !text.Contains("My mother", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_request_that_finds_others_waiting_is_not_the_first()
    {
        Somebody(MembershipRole.Owner);
        _waiting = 3;

        var notice = (await TellAsync<OrganizationRequestWaitingIntegrationEvent>(
            Opened(MembershipStatus.Requested))).Should().ContainSingle().Subject;

        notice.IsFirst.Should().BeFalse();
        notice.WaitingCount.Should().Be(3);
    }

    /// <summary>
    /// The first to wait is told about every time, so one person could otherwise have everybody who runs the
    /// place told over and over (owner, 24 Dec 2026).
    /// </summary>
    [Theory]
    [InlineData(23, false)]
    [InlineData(25, true)]
    public async Task Somebody_who_takes_a_request_back_and_asks_again_is_news_after_a_day(
        int hoursLater, bool isNews)
    {
        Somebody(MembershipRole.Owner);

        var membership = await WaitingAsync(UserId.New());

        membership.WithdrawRequest(Guid.NewGuid(), Now.AddHours(1)).IsSuccess.Should().BeTrue();
        await ShouldTellNobodyAsync(membership);

        AskAgain(membership, Now.AddHours(1 + hoursLater));

        (await TellAsync<OrganizationRequestWaitingIntegrationEvent>(membership))
            .Should().ContainSingle().Which.IsFirst.Should().Be(isNews);
    }

    /// <summary>They have had their answer, and the administrator who gave it knows that nobody waits now.</summary>
    [Fact]
    public async Task Somebody_declined_who_asks_again_is_news_at_once()
    {
        Somebody(MembershipRole.Owner);

        var membership = await WaitingAsync(UserId.New());

        membership.Reject(Guid.NewGuid(), Now.AddHours(1), UserId.New(), reason: null)
            .IsSuccess.Should().BeTrue();
        await TellAsync<OrganizationRequestDeclinedIntegrationEvent>(membership);

        AskAgain(membership, Now.AddHours(2));

        (await TellAsync<OrganizationRequestWaitingIntegrationEvent>(membership))
            .Should().ContainSingle().Which.IsFirst.Should().BeTrue();
    }

    [Fact]
    public async Task One_request_is_told_to_twenty_people_at_most()
    {
        var first = Somebody(MembershipRole.Owner);

        foreach (var _ in Enumerable.Range(0, 24))
        {
            Somebody(MembershipRole.Administrator);
        }

        var told = await TellAsync<OrganizationRequestWaitingIntegrationEvent>(Opened(MembershipStatus.Requested));

        told.Should().HaveCount(20);
        told[0].RecipientUserId.Should().Be(first, "whoever has been there longest is told first");
    }

    // ── Being declined ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Until this day the app told whoever was writing that the reason would not be sent, so a reason
    /// that does not say it may be shared stays where it was.
    /// </summary>
    [Theory]
    [InlineData("  We are full until March.  ", true, "We are full until March.")]
    [InlineData("  We are full until March.  ", false, null)]
    [InlineData("   ", true, null)]
    [InlineData(null, true, null)]
    public async Task Somebody_declined_is_told_and_given_a_reason_only_if_it_was_meant_for_them(
        string? written, bool isShared, string? given)
    {
        var applicant = UserId.New();
        var membership = await WaitingAsync(applicant);

        membership.Reject(Guid.NewGuid(), Now.AddHours(1), UserId.New(), written, isShared)
            .IsSuccess.Should().BeTrue();

        var notice = (await TellAsync<OrganizationRequestDeclinedIntegrationEvent>(membership))
            .Should().ContainSingle().Subject;

        notice.RecipientUserId.Should().Be(applicant.Value);
        notice.OrganizationName.Should().Be("Yaba Nigerian Association");
        notice.DeclinedAt.Should().Be(Now.AddHours(1));
        notice.Reason.Should().Be(given);

        // Shared or not, the organization keeps its own record of why.
        membership.History[^1].Reason.Should().Be(
            string.IsNullOrWhiteSpace(written) ? null : "We are full until March.");
    }

    /// <summary>Nothing checks how long a reason is on the way in, and the record keeps the start of it.</summary>
    [Fact]
    public async Task A_long_reason_is_sent_as_the_organization_keeps_it()
    {
        var membership = await WaitingAsync(UserId.New());

        membership.Reject(
                Guid.NewGuid(), Now.AddHours(1), UserId.New(), new string('a', 5000), isReasonShared: true)
            .IsSuccess.Should().BeTrue();

        (await TellAsync<OrganizationRequestDeclinedIntegrationEvent>(membership))
            .Should().ContainSingle().Which.Reason
            .Should().HaveLength(CommunityLifeLimits.MaxNoteLength)
            .And.Be(membership.History[^1].Reason);
    }

    // ── Being invited ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_invited_is_told_the_role_they_are_offered_and_nobody_is_told_that_they_said_no()
    {
        var invited = UserId.New();
        var membership = Opened(MembershipStatus.Invited, MembershipRole.Organizer, invited);

        var notice = (await TellAsync<OrganizationInvitationSentIntegrationEvent>(membership))
            .Should().ContainSingle().Subject;

        notice.RecipientUserId.Should().Be(invited.Value);
        notice.OrganizationName.Should().Be("Yaba Nigerian Association");
        notice.Role.Should().Be("Organizer");
        notice.InvitedAt.Should().Be(Now);

        // The same step in the record as a request that was declined, taken by the person it is about.
        membership.Reject(Guid.NewGuid(), Now.AddHours(1), invited, "Not for me.", isReasonShared: true)
            .IsSuccess.Should().BeTrue();

        await ShouldTellNobodyAsync(membership);
    }

    /// <summary>
    /// The step that raises the event comes before the new role is written, so the event carries the
    /// one they left with.
    /// </summary>
    [Fact]
    public async Task Somebody_invited_back_is_told_the_role_they_are_offered_now()
    {
        var administrator = UserId.New();
        var membership = Opened(MembershipStatus.Active, MembershipRole.Administrator);
        membership.Leave(Guid.NewGuid(), Now.AddDays(1)).IsSuccess.Should().BeTrue();
        membership.ClearDomainEvents();

        membership.MoveTo(MembershipStatus.Invited, Guid.NewGuid(), Now.AddDays(2), administrator)
            .IsSuccess.Should().BeTrue();
        membership.ChangeRole(MembershipRole.Volunteer, Now.AddDays(2), administrator)
            .IsSuccess.Should().BeTrue();

        (await TellAsync<OrganizationInvitationSentIntegrationEvent>(membership))
            .Should().ContainSingle("the role is part of the invitation, and not a second piece of news")
            .Which.Role.Should().Be("Volunteer");
    }

    [Fact]
    public async Task An_organization_nobody_outside_can_open_invites_in_silence()
    {
        _organization.Hide("Reported as an impersonation.", UserId.New(), Now);

        await ShouldTellNobodyAsync(Opened(MembershipStatus.Invited));

        _organization.Clear(UserId.New(), Now);
        _organization.Archive(Now, UserId.New(), "Wound up.").IsSuccess.Should().BeTrue();

        await ShouldTellNobodyAsync(Opened(MembershipStatus.Invited));

        // Brought back from the archive, it is a draft until somebody publishes it.
        _organization.RestoreFromArchive(Now, UserId.New()).IsSuccess.Should().BeTrue();

        await ShouldTellNobodyAsync(Opened(MembershipStatus.Invited));

        _organization.Publish(Now).IsSuccess.Should().BeTrue();

        (await TellAsync<OrganizationInvitationSentIntegrationEvent>(Opened(MembershipStatus.Invited)))
            .Should().ContainSingle("the same invitation is told once the page is open again");
    }

    /// <summary>The door is shut to anybody who asks. Somebody invited by name can still say yes.</summary>
    [Fact]
    public async Task An_organization_closed_to_requests_still_tells_somebody_it_invites()
    {
        _organization.UpdateContent(
                null, null, membershipPolicy: MembershipPolicy.Create(MembershipPolicyKind.Closed).Value)
            .IsSuccess.Should().BeTrue();

        (await TellAsync<OrganizationInvitationSentIntegrationEvent>(Opened(MembershipStatus.Invited)))
            .Should().ContainSingle();
    }

    // ── A new role ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(MembershipRole.Member, MembershipRole.Volunteer)]
    [InlineData(MembershipRole.Moderator, MembershipRole.Administrator)]
    public async Task A_bigger_role_is_told_to_the_member_who_has_it(MembershipRole from, MembershipRole to)
    {
        var member = UserId.New();
        var membership = Opened(MembershipStatus.Active, from, member);
        await ShouldTellNobodyAsync(membership);

        membership.ChangeRole(to, Now.AddDays(1), UserId.New()).IsSuccess.Should().BeTrue();

        var notice = (await TellAsync<OrganizationRoleRaisedIntegrationEvent>(membership))
            .Should().ContainSingle().Subject;

        notice.RecipientUserId.Should().Be(member.Value);
        notice.OrganizationName.Should().Be("Yaba Nigerian Association");
        notice.Role.Should().Be(to.ToString());
        notice.RaisedAt.Should().Be(Now.AddDays(1));
    }

    [Theory]
    [InlineData(MembershipRole.Owner, MembershipRole.Administrator)]
    [InlineData(MembershipRole.Administrator, MembershipRole.Member)]
    public async Task A_smaller_role_is_for_the_organization_to_tell(MembershipRole from, MembershipRole to)
    {
        var membership = Opened(MembershipStatus.Active, from);
        membership.ClearDomainEvents();

        membership.ChangeRole(to, Now.AddDays(1), UserId.New()).IsSuccess.Should().BeTrue();

        await ShouldTellNobodyAsync(membership);
    }

    /// <summary>Somebody becomes the owner by accepting, so the news is not news to them.</summary>
    [Fact]
    public async Task A_role_they_took_themselves_is_not_told()
    {
        var member = UserId.New();
        var membership = Opened(MembershipStatus.Active, person: member);
        membership.ClearDomainEvents();

        membership.ChangeRole(MembershipRole.Owner, Now.AddDays(1), member).IsSuccess.Should().BeTrue();

        await ShouldTellNobodyAsync(membership);
    }

    /// <summary>
    /// Being let in is told from another place, in other words. Being removed is not told at all, which
    /// was decided before this and is not changed by it.
    /// </summary>
    [Fact]
    public async Task Being_let_in_and_being_removed_send_none_of_these()
    {
        Somebody(MembershipRole.Owner);

        var membership = await WaitingAsync(UserId.New());

        membership.Approve(Guid.NewGuid(), Now.AddHours(1), UserId.New()).IsSuccess.Should().BeTrue();
        await ShouldTellNobodyAsync(membership);

        membership.Remove(Guid.NewGuid(), Now.AddDays(1), UserId.New(), "Never came.").IsSuccess.Should().BeTrue();
        await ShouldTellNobodyAsync(membership);
    }

    // ── The harness ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Hands the membership's events to both handlers, and answers what they published.</summary>
    private async Task<IReadOnlyList<T>> TellAsync<T>(OrganizationMembership membership)
        where T : IIntegrationEvent
    {
        _membership = membership;
        _published.Clear();

        // An aggregate that raised nothing would make every "nobody is told" below true.
        membership.DomainEvents.Should().NotBeEmpty();

        foreach (var raised in membership.DomainEvents.ToList())
        {
            await (raised switch
            {
                OrganizationMembershipStatusChangedDomainEvent moved => _services
                    .GetRequiredService<OrganizationMembershipNoticeEventHandler>()
                    .Handle(
                        new DomainEventNotification<OrganizationMembershipStatusChangedDomainEvent>(moved),
                        CancellationToken.None),

                OrganizationMembershipRoleChangedDomainEvent changed => _services
                    .GetRequiredService<OrganizationRoleNoticeEventHandler>()
                    .Handle(
                        new DomainEventNotification<OrganizationMembershipRoleChangedDomainEvent>(changed),
                        CancellationToken.None),

                _ => throw new InvalidOperationException($"No handler here for {raised.GetType().Name}.")
            });
        }

        membership.ClearDomainEvents();

        _published.Should().AllBeAssignableTo<T>();

        return [.. _published.Cast<T>()];
    }

    private async Task ShouldTellNobodyAsync(OrganizationMembership membership) =>
        (await TellAsync<IIntegrationEvent>(membership)).Should().BeEmpty();

    private Guid Somebody(MembershipRole role)
    {
        var person = Guid.NewGuid();
        _people.Add((person, role));

        return person;
    }

    /// <summary>Somebody whose request is waiting, and has already been told about.</summary>
    private async Task<OrganizationMembership> WaitingAsync(UserId person)
    {
        var membership = Opened(MembershipStatus.Requested, person: person);
        await TellAsync<OrganizationRequestWaitingIntegrationEvent>(membership);

        return membership;
    }

    private static void AskAgain(OrganizationMembership membership, DateTimeOffset at) =>
        membership.Rejoin(MembershipStatus.Requested, MembershipRole.Member, Guid.NewGuid(), at)
            .IsSuccess.Should().BeTrue();

    private OrganizationMembership Opened(
        MembershipStatus status,
        MembershipRole role = MembershipRole.Member,
        UserId? person = null,
        string? message = null) =>
        OrganizationMembership.Open(
            OrganizationMembershipId.From(Guid.NewGuid()),
            _organization.Id,
            person ?? UserId.New(),
            status,
            role,
            Guid.NewGuid(),
            Now,
            message).Value;

    private static Organization Draft() => Organization.Draft(
        OrganizationId.From(Guid.NewGuid()),
        UserId.New(),
        OrganizationName.Create("Yaba Nigerian Association").Value,
        CommunityLifeSlug.Create("yaba-nigerian-association").Value,
        CommunityLifeDescription.Create("A community body.").Value,
        "place-of-worship",
        CommunityLifeLocationContext.Create("NG", null, "Lagos").Value,
        Now).Value;
}
