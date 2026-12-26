using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Delivery;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What reaches the phone of somebody who runs an organization, or is given a role in one: no name on a
/// locked screen, and one push an hour at most about the same thing (owner, 22 Dec 2026).
/// <para>
/// <see cref="OrganizationNoticeTests"/> has the way from a request to these events, and the inbox. Here the
/// events are published directly, because an access token is checked against the machine's own time and the
/// clock has to move.
/// </para>
/// </summary>
public sealed class OrganizationNoticePushTests : IdentityTestBase<PushRecordingWebApplicationFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Guid _organization = Guid.NewGuid();

    public OrganizationNoticePushTests(PushRecordingWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Somebody_who_answers_every_request_at_once_hears_their_phone_once_an_hour()
    {
        var (member, phone) = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Noon);

        await PublishAsync(FirstRequest(member, _organization));

        var push = Factory.Pushes.To(phone).Should().ContainSingle().Subject;
        push.Title.Should().Be("Somebody wants to join");
        push.Body.Should().Be("An organisation you help to run has a request to answer.");

        // Nobody was waiting before either of these, so both are first again.
        await PublishAsync(FirstRequest(member, _organization));
        await PublishAsync(FirstRequest(member, _organization));

        Factory.Pushes.To(phone).Should().ContainSingle("the inbox has all three");

        await PublishAsync(FirstRequest(member, Guid.NewGuid()));
        Factory.Pushes.To(phone).Should().HaveCount(2, "a second organization has an hour of its own");

        Factory.Clock.MoveTo(Noon.AddMinutes(61));
        await PublishAsync(FirstRequest(member, _organization));
        Factory.Pushes.To(phone).Should().HaveCount(3);
    }

    /// <summary>
    /// Somebody who takes a request back and asks again is not the first to wait. This is what keeps them to one
    /// notice a day.
    /// </summary>
    [Fact]
    public async Task A_request_that_is_not_the_first_is_told_a_day_after_the_last_one_that_was()
    {
        var (member, phone) = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Noon);

        await PublishAsync(FirstRequest(member, _organization));

        // Past the hour that the phone is quiet for, so it is the day that holds these back.
        foreach (var hours in new[] { 2, 23 })
        {
            Factory.Clock.MoveTo(Noon.AddHours(hours));
            await PublishAsync(FirstRequest(member, _organization) with { IsFirst = false });
        }

        Factory.Pushes.To(phone).Should().ContainSingle();

        Factory.Clock.MoveTo(Noon.AddHours(25));
        await PublishAsync(FirstRequest(member, _organization) with { IsFirst = false });

        Factory.Pushes.To(phone).Should().HaveCount(2);
    }

    [Fact]
    public async Task A_role_taken_away_and_given_back_rings_once_and_being_asked_to_take_the_organization_over_always_does()
    {
        var (member, phone) = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Noon);

        await PublishAsync(Raised(member, "Administrator"));
        await PublishAsync(Raised(member, "Administrator"));

        Factory.Pushes.To(phone).Should().ContainSingle()
            .Which.Body.Should().Be("An organisation you belong to has given you a new role.");

        await PublishAsync(Offered(member));

        var asked = Factory.Pushes.To(phone).Skip(1).Should().ContainSingle().Subject;
        asked.Title.Should().Be("You are asked to take over an organisation");
        asked.Body.Should().Be("Its owner has asked you. You can accept or decline.");

        // Taken back and offered again. One notice is enough for a day.
        await PublishAsync(Offered(member));
        Factory.Pushes.To(phone).Should().HaveCount(2);
    }

    [Fact]
    public async Task Being_declined_and_being_invited_stay_off_the_phone()
    {
        var (member, phone) = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Noon);

        await PublishAsync(new OrganizationRequestDeclinedIntegrationEvent
        {
            OrganizationId = _organization,
            OrganizationName = "Lagos Supper Club",
            RecipientUserId = member,
            Reason = "We are full until March.",
            DeclinedAt = Factory.Clock.UtcNow
        });
        await PublishAsync(new OrganizationInvitationSentIntegrationEvent
        {
            OrganizationId = _organization,
            OrganizationName = "Lagos Supper Club",
            RecipientUserId = member,
            Role = "Volunteer",
            InvitedAt = Factory.Clock.UtcNow
        });

        Factory.Pushes.To(phone).Should().BeEmpty();
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    /// <summary>Tomorrow, UTC, which is the zone of a member who has set none.</summary>
    private static DateTimeOffset Noon => new(DateTime.UtcNow.Date.AddDays(1).AddHours(12), TimeSpan.Zero);

    private OrganizationRequestWaitingIntegrationEvent FirstRequest(Guid administrator, Guid organization) => new()
    {
        OrganizationId = organization,
        OrganizationName = "Lagos Supper Club",
        RecipientUserId = administrator,
        WaitingCount = 1,
        IsFirst = true,
        RequestedAt = Factory.Clock.UtcNow
    };

    private OrganizationRoleRaisedIntegrationEvent Raised(Guid member, string role) => new()
    {
        OrganizationId = _organization,
        OrganizationName = "Lagos Supper Club",
        RecipientUserId = member,
        Role = role,
        RaisedAt = Factory.Clock.UtcNow
    };

    private OrganizationOwnershipOfferedIntegrationEvent Offered(Guid member) => new()
    {
        OrganizationId = _organization,
        OrganizationName = "Lagos Supper Club",
        RecipientUserId = member,
        OfferedAt = Factory.Clock.UtcNow,
        ExpiresAt = Factory.Clock.UtcNow.AddDays(14)
    };

    private async Task<(Guid UserId, string PushToken)> SignInWithPhoneAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        // What signing up sends goes out before there is a phone.
        await DeliverAsync();

        var token = $"push-token-{Guid.NewGuid():N}";
        var registered = await HttpClient.PutAsJsonAsync(
            "/api/v1/notifications/devices", new { token, platform = "Android" }, JsonOptions);

        registered.IsSuccessStatusCode.Should().BeTrue(await registered.Content.ReadAsStringAsync());

        return (auth.User.Id, token);
    }

    private async Task PublishAsync(IIntegrationEvent fact)
    {
        await Factory.PublishFactsAsync(fact);
        await DeliverAsync();
    }

    private async Task DeliverAsync()
    {
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>().RunAsync(batchSize: 500);
    }
}
