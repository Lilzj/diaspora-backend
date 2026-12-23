using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Somebody who asks for their account to be deleted is told it is hidden straight away. Their place in a
/// community goes with the account thirty days later, so they are on none of its lists from the moment they ask,
/// and a community or a membership programme that nobody else keeps going is not offered to anybody
/// (23 Dec 2026).
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityProgrammeHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/communities";

    private static readonly TestStreet Street = new(-4.6259, 55.4605);

    public CommunityProgrammeHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task They_are_on_none_of_a_communitys_lists_while_they_wait()
    {
        var owner = await MemberAsync();
        var leaving = await MemberAsync();
        var other = await MemberAsync();
        var guest = Factory.CreateClient();

        var community = await CommunityAsync(owner, Words("islanders"));
        await JoinAsync(leaving, community);
        await JoinAsync(other, community);
        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/{community}/members/{leaving.Id}/roles", new { role = "Moderator", granted = true }, JsonOptions));

        var initiative = (await PostAsync(owner, $"{Root}/{community}/initiatives", new
        {
            title = "Clean the beach",
            description = "Every first Saturday."
        })).GetProperty("id").GetGuid();
        await PostAsync(leaving, $"{Root}/{community}/initiatives/{initiative}/participation");

        await HiddenWhileWaitingAsync(leaving, new Dictionary<string, Func<Task<int>>>
        {
            ["who belongs"] = Lists(other.Client, $"{Root}/{community}/members", leaving.Id),
            ["who holds a role"] = Lists(guest, $"{Root}/{community}/roles", leaving.Id),
            ["who takes part"] = Lists(
                guest, $"{Root}/{community}/initiatives/{initiative}/participants", leaving.Id),
            ["the number who take part"] = async () =>
                (await GetAsync(guest, $"{Root}/{community}/initiatives/{initiative}"))
                .GetProperty("participantCount").GetInt32()
        });

        (await Lists(other.Client, $"{Root}/{community}/members", other.Id)())
            .Should().Be(1, "the others are still there");
    }

    /// <summary>
    /// The erasure archives it, and an archived community is off the directory while its own page still says what
    /// it was.
    /// </summary>
    [Fact]
    public async Task A_community_nobody_else_belongs_to_is_out_of_the_directory()
    {
        var founder = await MemberAsync();
        var joining = await MemberAsync();
        var guest = Factory.CreateClient();

        var words = Words("seafarers");
        var community = await CommunityAsync(founder, words);
        var directory = Says(guest, $"{Root}?query={words}", community);

        await HiddenWhileWaitingAsync(founder, new Dictionary<string, Func<Task<int>>>
        {
            ["the directory"] = directory
        });

        await JoinAsync(joining, community);
        await AskToBeDeletedAsync(joining);

        (await directory()).Should().Be(1, "its owner is not the one who is leaving");
        (await Opens(guest, $"{Root}/{community}")()).Should().Be(1);

        // Somebody may have joined at the very moment the owner asked. Then the deletion has to wait for them.
        await SignInAgainAsync(joining);
        await Factory.DeletionDueAtAsync(founder.Id, DateTimeOffset.UtcNow.AddDays(20));

        (await directory()).Should().Be(1, "it does not close while somebody else belongs to it");
    }

    /// <summary>
    /// Whoever joined would have nobody to run it, and the account could not be deleted while they belong. To
    /// follow it is not to belong to it.
    /// </summary>
    [Fact]
    public async Task Nobody_joins_a_community_that_closes_with_the_account_of_its_owner()
    {
        var founder = await MemberAsync();
        var staying = await MemberAsync();
        var joining = await MemberAsync();

        var membership = $"{Root}/{await CommunityAsync(founder, Words("weavers"))}/membership";
        var other = $"{Root}/{await CommunityAsync(staying, Words("potters"))}/membership";

        await AskToBeDeletedAsync(founder);

        (await RefusalAsync(joining, membership, new { action = "join" })).Should().Be("communities.community.not-joinable");
        await PostAsync(joining, membership, new { action = "follow" });
        await PostAsync(joining, other, new { action = "join" });

        await SignInAgainAsync(founder);
        await PostAsync(joining, membership, new { action = "join" });
    }

    /// <summary>It belongs to an organization that closes with the account.</summary>
    [Fact]
    public async Task The_membership_programme_of_an_organization_that_closes_is_offered_to_nobody()
    {
        var founder = await MemberAsync();
        var reader = await MemberAsync();

        var words = Words("friends");
        var organization = await OrganizationAsync(founder, words, Street);
        var programme = await DataAsync(await founder.Client.PutAsJsonAsync($"{Root}/{organization}/membership", new
        {
            summary = "Join us.",
            visibility = "Public",
            isOpen = true,
            requiresApproval = false,
            tiers = new[] { new { name = "Supporter", description = "Free.", billingPeriod = "Yearly", sortOrder = 0 } }
        }, JsonOptions));

        await HiddenWhileWaitingAsync(founder, new Dictionary<string, Func<Task<int>>>
        {
            ["what one may join"] = Lists(
                reader.Client, $"{Root}/memberships/discover?query={words}", organization),
            ["the search"] = Lists(reader.Client, $"{Root}/search?q={words}&types=membership", organization),
            ["the programme"] = Opens(reader.Client, $"{Root}/{organization}/membership")
        });

        var application = new { tierId = programme.GetProperty("tiers")[0].GetProperty("tierId").GetGuid() };

        await AskToBeDeletedAsync(founder);
        await RefusesAsForNothingAsync(
            reader.Client, HttpMethod.Post, Root + "/{0}/memberships/applications", organization, application);

        await SignInAgainAsync(founder);
        await PostAsync(reader, $"{Root}/{organization}/memberships/applications", application);
    }

    private static async Task JoinAsync(WaitingTestMember person, string community)
    {
        await PostAsync(person, $"{Root}/{community}/membership", new { action = "join" });
        await DataAsync(await person.Client.PutAsJsonAsync(
            $"{Root}/{community}/membership/visibility", new { visibility = "Public" }, JsonOptions));
    }
}
