using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The review queue for new communities, end to end over the wire.
/// <para>
/// A member who starts a community is told Diaspora reviews it first, and it is proposed Pending.
/// Opening it was possible (<c>POST /communities/{idOrSlug}/open</c>), but until 16 Dec 2026 nothing
/// listed a Pending community — the directory shows only Active and Suspended ones — so no
/// administrator could find one to open, and every community a member started waited forever.
/// These tests propose through the same route the app uses, so the queue is read exactly as a
/// member's proposal arrives.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityReviewQueueTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/communities";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityReviewQueueTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// <b>An administrator finds a member's proposal on the queue, with who proposed it.</b> The
    /// name is what the console shows; it is null rather than an identifier when it cannot be
    /// resolved, so the identifier is asserted separately.
    /// </summary>
    [Fact]
    public async Task An_administrator_finds_a_proposed_community_with_who_proposed_it()
    {
        var (ownerId, communityId) = await ProposeAsMemberAsync("Review queue probe");

        await SignInAsRoleAsync("Admin");

        var queue = await ReadDataAsync<List<PendingDto>>(await HttpClient.GetAsync($"{Root}/pending"));

        var row = queue.Should().ContainSingle(item => item.Community.Id == communityId).Subject;

        row.Community.Status.Should().Be("Pending");
        row.Community.Visibility.Should().Be("Unlisted");
        row.OwnerUserId.Should().Be(ownerId);
        row.OwnerName.Should().NotBeNullOrWhiteSpace();
    }

    /// <summary>
    /// <b>Opening a community takes it off the queue.</b> The queue is what is still waiting, not a
    /// history: a row that stayed after opening would ask staff to open it twice.
    /// </summary>
    [Fact]
    public async Task Opening_a_community_takes_it_off_the_queue()
    {
        var (_, communityId) = await ProposeAsMemberAsync("Review queue opened");

        await SignInAsRoleAsync("Admin");

        var opened = await HttpClient.PostAsync($"{Root}/{communityId}/open", content: null);
        opened.StatusCode.Should().Be(HttpStatusCode.OK, await opened.Content.ReadAsStringAsync());

        var queue = await ReadDataAsync<List<PendingDto>>(await HttpClient.GetAsync($"{Root}/pending"));

        queue.Should().NotContain(item => item.Community.Id == communityId);
    }

    /// <summary>
    /// <b>A member who is not an administrator is refused, and told why.</b> Deciding which
    /// communities open is administrative — the same line <c>open</c> draws — so a moderator or an
    /// ordinary member reads nothing here.
    /// </summary>
    [Fact]
    public async Task A_member_who_is_not_an_administrator_is_refused_the_queue()
    {
        // Proposing leaves the client signed in as that ordinary member.
        await ProposeAsMemberAsync("Review queue refusal");

        var response = await HttpClient.GetAsync($"{Root}/pending");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain("platform-administrators-only");
    }

    /// <summary>
    /// <b>The route itself refuses a caller with no account.</b> It declares its authorization on
    /// the route, as a new route must (RouteAuthorizationCoverageTests), not only on the request.
    /// </summary>
    [Fact]
    public async Task A_caller_with_no_account_is_refused_at_the_route()
    {
        using var anonymous = Factory.CreateClient();

        var response = await anonymous.GetAsync($"{Root}/pending");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>Proposes a community as a fresh verified member, who stays signed in.</summary>
    private async Task<(Guid OwnerId, Guid CommunityId)> ProposeAsMemberAsync(string name)
    {
        var (_, member) = await RegisterVerifiedMemberAsync();

        HttpClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", member.Tokens.AccessToken);

        var proposed = await ReadDataAsync<MembershipDto>(await HttpClient.PostAsJsonAsync(Root, new
        {
            name = $"{name} {Guid.NewGuid():N}",
            type = "InterestCommunity",
            visibility = "Unlisted",
            tagline = "A probe for the review queue."
        }));

        return (member.User.Id, proposed.CommunityId);
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(
            "the request should have succeeded, and the body says why it did not: {0}", body);

        var envelope = JsonSerializer.Deserialize<EnvelopeDto<T>>(body, JsonOptions);

        envelope.Should().NotBeNull();
        envelope!.Data.Should().NotBeNull();

        return envelope.Data!;
    }

    // ── Wire shapes, re-declared, so a change to the contract fails here. ───────────────────────

    private sealed record EnvelopeDto<T>(T? Data);

    private sealed record MembershipDto(Guid CommunityId);

    private sealed record PendingDto(CommunityDto Community, Guid? OwnerUserId, string? OwnerName);

    private sealed record CommunityDto(Guid Id, string Slug, string Name, string Status, string Visibility);
}
