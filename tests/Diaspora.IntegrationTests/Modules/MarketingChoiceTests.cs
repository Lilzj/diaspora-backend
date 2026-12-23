using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Contracts.Notifications.V1.Events;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using Diaspora.Platform.Messaging.Outbox.Model;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Whether a member wants news by email: asked at sign-up, changed in settings, off until they say yes
/// (23 Dec 2026). The choice travels with the registration, which reaches Notifications through the outbox and
/// so after the answer to the sign-up, and possibly after the member has already saved a setting.
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class MarketingChoiceTests : PooledIdentityTestBase
{
    private const string Settings = "/api/v1/notifications/preferences";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public MarketingChoiceTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_choice_at_sign_up_is_kept_with_when_and_where_it_was_made(bool choice)
    {
        await SignUpAsync(choice);
        await Factory.DrainOutboxAsync();

        (await AllowsMarketingAsync()).Should().Be(choice);

        var download = await DownloadAsync();
        download.GetProperty("allowsMarketing").GetBoolean().Should().Be(choice);
        download.GetProperty("marketingChosenIn").GetString().Should().Be("sign-up", "a no is a choice as much as a yes");
        download.GetProperty("marketingChosenAt").GetDateTimeOffset().Should()
            .BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task An_app_that_does_not_ask_leaves_it_off_and_nothing_says_it_was_chosen()
    {
        await SignUpAsync(choice: null);
        await Factory.DrainOutboxAsync();

        (await AllowsMarketingAsync()).Should().BeFalse();

        var download = await DownloadAsync();
        download.GetProperty("allowsMarketing").GetBoolean().Should().BeFalse();
        download.GetProperty("marketingChosenAt").ValueKind.Should().Be(JsonValueKind.Null);
        download.GetProperty("marketingChosenIn").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_choice_in_settings_takes_the_place_of_the_one_at_sign_up()
    {
        await SignUpAsync(choice: true);
        await Factory.DrainOutboxAsync();
        var signedUp = (await DownloadAsync()).GetProperty("marketingChosenAt").GetDateTimeOffset();

        await SaveSettingsAsync(new { allowsMarketing = false });

        (await AllowsMarketingAsync()).Should().BeFalse();

        var download = await DownloadAsync();
        download.GetProperty("marketingChosenIn").GetString().Should().Be("settings");
        download.GetProperty("marketingChosenAt").GetDateTimeOffset().Should().BeAfter(signedUp);
    }

    /// <summary>
    /// The app saves the phone's time zone after the first sign-in, so the settings can exist before the news of
    /// the sign-up arrives. The box they ticked still counts.
    /// </summary>
    [Fact]
    public async Task Settings_saved_before_the_sign_up_is_heard_of_do_not_lose_the_choice()
    {
        await SignUpAsync(choice: true);
        await SaveSettingsAsync(new { timeZoneId = "Africa/Lagos" });
        await Factory.DrainOutboxAsync();

        (await AllowsMarketingAsync()).Should().BeTrue();

        var download = await DownloadAsync();
        download.GetProperty("marketingChosenIn").GetString().Should().Be("sign-up");
        download.GetProperty("timeZone").GetString().Should().Be("Africa/Lagos", "what they set since is theirs too");
    }

    [Fact]
    public async Task A_choice_made_in_settings_before_the_sign_up_is_heard_of_stands()
    {
        await SignUpAsync(choice: true);
        await SaveSettingsAsync(new { allowsMarketing = false });
        await Factory.DrainOutboxAsync();

        (await AllowsMarketingAsync()).Should().BeFalse("it is the later of the two");
        (await DownloadAsync()).GetProperty("marketingChosenIn").GetString().Should().Be("settings");
    }

    /// <summary>The outbox may deliver the news of a sign-up again, days after the member changed their mind.</summary>
    [Fact]
    public async Task A_sign_up_heard_of_again_does_not_bring_the_old_answer_back()
    {
        var member = await SignUpAsync(choice: true);
        await Factory.DrainOutboxAsync();
        await SaveSettingsAsync(new { allowsMarketing = false });

        await Factory.PublishFactsAsync(new UserRegisteredIntegrationEvent
        {
            UserId = member,
            FullName = "Amara Okafor",
            Nationality = "NG",
            CountryOfResidence = "CA",
            PreferredLanguage = "en",
            AllowsMarketing = true
        });
        await Factory.DrainOutboxAsync();

        (await AllowsMarketingAsync()).Should().BeFalse();
        (await DownloadAsync()).GetProperty("marketingChosenIn").GetString().Should().Be("settings");
    }

    /// <summary>
    /// Other modules hear that the settings changed, and never how. If only a yes were announced, the announcement
    /// would be the yes, so somebody who ticked the box and somebody who left it alone read exactly alike.
    /// </summary>
    [Fact]
    public async Task What_is_announced_about_a_sign_up_never_says_which_way()
    {
        var ticked = await SignUpAsync(choice: true);
        var leftAlone = await SignUpAsync(choice: false);
        await Factory.DrainOutboxAsync();

        var yes = await AnnouncedAsync(ticked);
        var no = await AnnouncedAsync(leftAlone);

        yes.Should().Contain(announced => announced.Contains("Marketing", StringComparison.Ordinal));
        no.Should().Equal(yes);
    }

    // ── Steps ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Signs somebody up as an app would, and signs them in. The registration waits in the outbox.</summary>
    private async Task<Guid> SignUpAsync(bool? choice)
    {
        var phone = NextPhoneNumber();
        var body = JsonSerializer.SerializeToNode(RegistrationFor(phone), Json)!.AsObject();
        body.Remove("allowsMarketing");

        if (choice is { } said)
        {
            body["allowsMarketing"] = said;
        }

        using var response = await HttpClient.PostAsJsonAsync<JsonObject>("/api/v1/auth/register", body);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());

        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(
            await Api.VerifyPhoneAsync(new VerifyPhoneRequest
            {
                PhoneNumber = phone,
                Code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification),
                Platform = "Android",
                AppVersion = "1.0.0"
            }));

        Api.Authenticate(auth.Tokens.AccessToken);

        return auth.User.Id;
    }

    private async Task SaveSettingsAsync(object change)
    {
        using var response = await HttpClient.PutAsJsonAsync(Settings, change);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task<bool> AllowsMarketingAsync() =>
        (await DataAsync(Settings)).GetProperty("communication").GetProperty("allowsMarketing").GetBoolean();

    /// <summary>The settings, as the member's own download has them.</summary>
    private async Task<JsonElement> DownloadAsync() =>
        (await DataAsync("/api/v1/privacy/export")).GetProperty("sections").EnumerateArray()
            .Single(section => section.GetProperty("dataSet").GetString() == "notification settings")
            .GetProperty("records").EnumerateArray().Should().ContainSingle().Subject;

    private async Task<JsonElement> DataAsync(string address)
    {
        using var response = await HttpClient.GetAsync(address);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    /// <summary>
    /// Everything other modules were told about one member's settings, without what differs between any two
    /// events: who, when, and the event's own identifier.
    /// </summary>
    private async Task<List<string>> AnnouncedAsync(Guid member)
    {
        var payloads = await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.EventType.Contains(nameof(PreferenceChangedIntegrationEvent))
                && row.Payload.Contains(member.ToString()))
            .OrderBy(row => row.Sequence)
            .Select(row => row.Payload)
            .ToListAsync());

        return
        [
            .. payloads.Select(payload =>
            {
                var told = JsonNode.Parse(payload)!.AsObject();

                foreach (var always in told.Select(field => field.Key).ToList()
                             .Where(name => name.ToUpperInvariant() is "USERID" or "CHANGEDAT" or "EVENTID" or "OCCURREDAT"))
                {
                    told.Remove(always);
                }

                return told.ToJsonString();
            })
        ];
    }
}
