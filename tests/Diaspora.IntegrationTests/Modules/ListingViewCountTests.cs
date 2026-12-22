using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Marketplace.Contracts.V1.Responses;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A marketplace listing's view count, read back by the seller — 22 Dec 2026.
/// <para>
/// A listing has two addresses. Opened by id, a visit was counted and saved. Opened by slug, it was counted on a
/// row that had only been loaded to be read: the visitor was shown the new number, and the seller never was.
/// </para>
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class ListingViewCountTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/marketplace";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ListingViewCountTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("id")]
    [InlineData("slug")]
    public async Task A_visit_is_counted_whichever_address_the_listing_is_opened_by(string address)
    {
        var seller = await MemberAsync();
        var visitor = await MemberAsync();
        var listing = await PublishAsync(seller);

        var page = address == "slug"
            ? $"{Root}/listings/by-slug/{listing.Slug}"
            : $"{Root}/listings/{listing.ListingId}";

        // The seller's own visits never count, which is what lets them read the number back.
        (await OpenAsync(seller, page)).Views.Should().Be(0);

        await OpenAsync(visitor, page);
        await OpenAsync(visitor, page);

        var counted = await OpenAsync(seller, page);

        counted.Views.Should().Be(2);
        counted.UniqueViews.Should().Be(1, "the same visitor came twice");
    }

    private static async Task<ListingEngagementResponse> OpenAsync(HttpClient reader, string page)
    {
        var response = await reader.GetAsync(page);
        await SucceededAsync(response);

        return (await IdentityApiClient.ReadDataAsync<ListingResponse>(response)).Engagement;
    }

    private static async Task SucceededAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");
    }

    private async Task<HttpClient> MemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return client;
    }

    private static async Task<ListingResponse> PublishAsync(HttpClient seller)
    {
        await SucceededAsync(await seller.PostAsJsonAsync(
            $"{Root}/sellers", new { displayName = "Port Louis Cycles", countryCode = "MU", kind = "Individual" }, JsonOptions));

        var created = await seller.PostAsJsonAsync($"{Root}/listings", new
        {
            title = $"Road bicycle {Guid.NewGuid():N}",
            description = "Steel frame, new tyres, rides well.",
            categoryKey = "bicycles",
            countryCode = "MU",
            listingType = "FixedPrice",
            condition = "Good",
            price = 4500,
            currency = "MUR",
            offersPickup = true,
            mediaIds = new[] { Guid.NewGuid() }
        }, JsonOptions);
        await SucceededAsync(created);

        var listing = await IdentityApiClient.ReadDataAsync<ListingResponse>(created);

        await SucceededAsync(await seller.PostAsJsonAsync(
            $"{Root}/listings/{listing.ListingId}/publish", new { activateImmediately = true }, JsonOptions));

        return listing;
    }
}
