using System.Net.Http.Json;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Delivery;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The phone of somebody who has asked for their account to be deleted (23 Dec 2026). Asking signs them out
/// everywhere, and the phone they asked on kept ringing until the day came.
/// </summary>
public sealed class PushesWhileLeavingTests : IdentityTestBase<PushRecordingWebApplicationFactory>
{
    public PushesWhileLeavingTests(PushRecordingWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Their_phone_is_quiet_until_they_sign_in_again_and_the_app_has_everything()
    {
        var (phone, member, token) = await SignInWithPhoneAsync();

        // This one waits for the daily push, which is not due before they ask.
        await PublishAsync(Badge(member));
        await AskToBeDeletedAsync();

        Factory.Clock.MoveTo(Tomorrow(hour: 8));
        await SendDailyPushesAsync();
        await PublishAsync(Raised(member));

        Factory.Pushes.To(token).Should().BeEmpty();

        await PublishAsync(SignInPaused(member));

        Factory.Pushes.To(token).Should().ContainSingle(
            "nobody can switch off the notice that somebody is guessing their password");

        Factory.Clock.Reset();
        await SignInAgainAsync(phone);

        (await RulesOfTheirNoticesAsync(member)).Should().Contain(
            ["trust.badge.awarded", "organizations.role.raised", "security.sign-in.paused"]);

        Factory.Clock.MoveTo(Tomorrow(hour: 12));
        await PublishAsync(Raised(member));

        Factory.Pushes.To(token).Should().HaveCount(2, "they are a member like any other again");
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    /// <summary>A minute past the hour, UTC, which is the zone of a member who has set none.</summary>
    private static DateTimeOffset Tomorrow(int hour) =>
        new(DateTime.UtcNow.Date.AddDays(1).AddHours(hour).AddMinutes(1), TimeSpan.Zero);

    private static BadgeAwardedIntegrationEvent Badge(Guid member) => new()
    {
        UserId = member,
        Badge = "Community builder",
        AwardedAt = DateTimeOffset.UtcNow
    };

    /// <summary>In an organization of its own each time, because one rings once an hour at most.</summary>
    private OrganizationRoleRaisedIntegrationEvent Raised(Guid member) => new()
    {
        OrganizationId = Guid.NewGuid(),
        OrganizationName = "Lagos Supper Club",
        RecipientUserId = member,
        Role = "Administrator",
        RaisedAt = Factory.Clock.UtcNow
    };

    private UserSignInPausedIntegrationEvent SignInPaused(Guid member) => new()
    {
        UserId = member,
        FailedAttempts = 5,
        PausedAt = Factory.Clock.UtcNow,
        PausedUntil = Factory.Clock.UtcNow.AddMinutes(15)
    };

    private async Task<(string Phone, Guid Member, string PushToken)> SignInWithPhoneAsync()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        // What signing up sends goes out before there is a phone.
        await DeliverAsync();

        var token = $"push-token-{Guid.NewGuid():N}";
        await EnsureSuccessAsync(await HttpClient.PutAsJsonAsync(
            "/api/v1/notifications/devices", new { token, platform = "Android" }));

        return (phone, auth.User.Id, token);
    }

    private async Task AskToBeDeletedAsync() =>
        await EnsureSuccessAsync(await HttpClient.PostAsJsonAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" }));

    private async Task SignInAgainAsync(string phone)
    {
        Api.ClearAuthentication();

        var signedIn = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(await Api.LoginAsync(
            new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));

        Api.Authenticate(signedIn.Tokens.AccessToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

    private Task<List<string?>> RulesOfTheirNoticesAsync(Guid member) =>
        Factory.ReadAsync(db => db.Set<Notification>().AsNoTracking()
            .Where(notice => notice.RecipientUserId == UserId.From(member))
            .Select(notice => notice.RuleKey)
            .ToListAsync());

    private async Task PublishAsync(IIntegrationEvent fact)
    {
        await Factory.PublishFactsAsync(fact);
        await DeliverAsync();
    }

    private async Task SendDailyPushesAsync()
    {
        using var sweep = ActivatorUtilities.CreateInstance<NotificationDigestSweep>(Factory.Services);

        await sweep.RunOnceAsync(CancellationToken.None);
        await DeliverAsync();
    }

    private async Task DeliverAsync()
    {
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>().RunAsync(batchSize: 500);
    }
}
