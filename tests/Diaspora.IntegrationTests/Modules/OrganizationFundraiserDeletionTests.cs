using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Money in a fundraiser holds an account deletion up only for somebody who is needed to settle it. For an
/// organisation's that is the last person who runs it, and not whoever started it (23 Dec 2026).
/// </summary>
[Collection(FinanceCollection.Name)]
public sealed class OrganizationFundraiserDeletionTests : CampaignTestBase<CustomWebApplicationFactory>
{
    private const string Organizations = $"{CommunityLife}/organizations";

    public OrganizationFundraiserDeletionTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Whoever_started_it_may_go_when_others_can_settle_it()
    {
        var (_, _, organizer, fundraiser) = await FundraiserAsync();

        ActAs(organizer);
        (await HoldingBackAsync()).Should().NotContainKey(fundraiser, "its owner can settle it");
    }

    [Fact]
    public async Task The_last_one_there_settles_it_first_whoever_started_it()
    {
        var (organization, owner, organizer, fundraiser) = await FundraiserAsync();

        ActAs(owner);
        (await HoldingBackAsync()).Should().NotContainKey(fundraiser, "the administrator can settle it");

        // Whoever started it leaves the committee, and with it the right to settle anything.
        ActAs(organizer);
        await OkAsync(await HttpClient.DeleteAsync(Address($"{Organizations}/{organization}/members/me")));
        (await HoldingBackAsync()).Should().NotContainKey(fundraiser, "they cannot settle it, so it must not hold them");

        ActAs(owner);
        (await HoldingBackAsync()).Should().ContainKey(fundraiser).WhoseValue.Should().Be(
            "Your organisation’s fundraiser “Help Ada travel home” still holds 25.00 GBP in donations. Settle the money and close it first.");
    }

    /// <summary>An organisation of two, and a fundraiser of it that its administrator started and somebody gave to.</summary>
    private async Task<(Guid Organization, string Owner, string Organizer, Guid Fundraiser)> FundraiserAsync()
    {
        var owner = await SignedInMemberAsync();
        var organization = (await OkAsync(await HttpClient.PostAsJsonAsync(Address(Organizations), new
        {
            name = $"Association {Guid.NewGuid():N}",
            summary = "People who look after each other.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            mission = "To look after each other.",
            membershipPolicy = "Open"
        }))).GetProperty("organizationId").GetGuid();
        await OkAsync(await HttpClient.PostAsync(Address($"{Organizations}/{organization}/publish"), content: null));

        var organizer = await SignedInMemberAsync();
        var members = $"{Organizations}/{organization}/members";
        var membership = (await OkAsync(await HttpClient.PostAsJsonAsync(Address(members), new { })))
            .GetProperty("membershipId").GetGuid();

        ActAs(owner.Token);
        await OkAsync(await HttpClient.PutAsJsonAsync(
            Address($"{members}/{membership}/role"), new { role = "Administrator" }));

        ActAs(organizer.Token);
        var fundraiser = (await OkAsync(await PostCampaignAsync(organizationId: organization)))
            .GetProperty("campaignId").GetGuid();
        await OkAsync(await TransitionAsync(fundraiser, "submit"));
        var cause = (await OkAsync(await TransitionAsync(fundraiser, "publish"))).GetProperty("causeCode").GetString()!;

        await MemberAsync();
        await DonateAsync(cause, 25m);

        return (organization, owner.Token, organizer.Token, fundraiser);
    }

    /// <summary>What the member is told to settle first: the sentence, by what it is about.</summary>
    private async Task<Dictionary<Guid, string>> HoldingBackAsync() =>
        (await OkAsync(await HttpClient.GetAsync(Address("/api/v1/privacy/deletion/preview"))))
        .GetProperty("blockers").EnumerateArray()
        .Where(blocker => blocker.GetProperty("kind").GetString() == "CampaignHoldingDonations")
        .ToDictionary(
            blocker => blocker.GetProperty("subjectId").GetGuid(),
            blocker => blocker.GetProperty("description").GetString()!);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Created], body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }

    private static Uri Address(string path) => new(path, UriKind.Relative);
}
