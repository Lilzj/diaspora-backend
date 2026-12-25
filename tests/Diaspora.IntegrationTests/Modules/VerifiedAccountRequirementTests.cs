using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The places where somebody else may ask for a verified account: volunteering where an age is set, a membership that
/// requires a check, and a product for verified members (25 Dec 2026).
/// <para>
/// Each of them looked for the member's standing in a claim that no token has ever carried, and took the missing claim
/// for "no". So members who had passed a check were refused like everybody else, and nothing failed: a claim that is
/// not there looks just like somebody who is not verified.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class VerifiedAccountRequirementTests : TrustOutcomeTestBase
{
    private const string Communities = "/api/v1/communities";
    private const string Opportunities = Communities + "/volunteer/opportunities";
    private const string Organizations = "/api/v1/community-life/organizations";
    private const string Financial = "/api/v1/financial";

    public VerifiedAccountRequirementTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Volunteering where an age is set ─────────────────────────────────────────────────────

    [Fact]
    public async Task A_verified_member_can_volunteer_where_an_age_is_set()
    {
        var work = await WorkAsync(minimumAge: 18);
        var member = await MemberAsync();
        var open = new Opportunity(work.Id, "NotApplied", CanApply: true, CannotApplyReason: null);

        (await OpportunityAsync(member, work)).Should().Be(open);
        (await ListedAsync(member, work)).Should().Be(open, "the list answers like the page");

        await SucceededAsync(await VolunteerAsync(member, work));

        (await OpportunityAsync(member, work)).MyApplicationStatus.Should().Be("Pending");
    }

    /// <summary>
    /// The platform holds nobody's date of birth. A check is what it can ask for, so a check is what the person hears
    /// about, on the page and from the refusal alike.
    /// </summary>
    [Fact]
    public async Task Somebody_with_only_a_confirmed_phone_is_told_that_a_check_lets_them_volunteer()
    {
        const string why = "This opportunity is for volunteers aged 18 and over, and asks for a verified account.";

        var work = await WorkAsync(minimumAge: 18);
        var (phone, newcomer) = await NewcomerWithPhoneAsync();
        var closed = new Opportunity(work.Id, "NotApplied", CanApply: false, why);

        (await OpportunityAsync(newcomer, work)).Should().Be(closed);
        await RefusedAsync(
            await VolunteerAsync(newcomer, work),
            HttpStatusCode.Forbidden,
            new Refusal("communities.volunteer-opportunity.verification-required", why));
        (await OpportunityAsync(newcomer, work)).Should().Be(closed, "nothing was stored");

        await SucceededAsync(await VolunteerAsync(newcomer, await WorkAsync(minimumAge: null)));

        var verified = await PassACheckAsync(phone, newcomer);
        await SucceededAsync(await VolunteerAsync(verified, work));
    }

    // ── A membership that requires a check ───────────────────────────────────────────────────

    [Fact]
    public async Task A_verified_member_can_join_a_membership_that_requires_a_check()
    {
        var membership = await MembershipAsync();
        var member = await MemberAsync();

        await ShouldReadAsync(member, membership, "Eligible", isMet: true);

        await SucceededAsync(await JoinAsync(member, membership));

        await ShouldReadAsync(member, membership, "Active", isMet: true);
    }

    [Fact]
    public async Task Somebody_with_only_a_confirmed_phone_is_told_what_a_membership_still_needs()
    {
        var membership = await MembershipAsync();
        var (phone, newcomer) = await NewcomerWithPhoneAsync();

        await ShouldReadAsync(newcomer, membership, "Ineligible", isMet: false);
        await RefusedAsync(
            await JoinAsync(newcomer, membership),
            HttpStatusCode.Conflict,
            new Refusal(
                "communities.membership.requirements-not-met",
                "You do not meet this tier's requirements yet. Still needed: A verified account."));
        await ShouldReadAsync(newcomer, membership, "Ineligible", isMet: false);

        var verified = await PassACheckAsync(phone, newcomer);
        await SucceededAsync(await JoinAsync(verified, membership));
    }

    // ── Neither, while suspended ─────────────────────────────────────────────────────────────

    /// <summary>Whatever they had proven. The platform stops them before either question is put.</summary>
    [Fact]
    public async Task A_suspended_member_can_do_neither()
    {
        var work = await WorkAsync(minimumAge: 18);
        var membership = await MembershipAsync();
        var (phone, auth) = await RegisterVerifiedMemberAsync();

        await SuspendAsync(auth.User.Id, await StaffAsync("Admin"), await StaffAsync("Admin"));
        var suspended = await SignInAsync(phone);

        await StoppedAsync(await VolunteerAsync(suspended, work));
        await StoppedAsync(await JoinAsync(suspended, membership));

        static async Task StoppedAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
            body.Should().NotContain("communities.", "it is not the organisation that turns them away");
        }
    }

    // ── A product for verified members ───────────────────────────────────────────────────────

    /// <summary>Staff may ask the same of anything they put on sale. Nothing on sale today does.</summary>
    [Fact]
    public async Task A_product_for_verified_members_is_on_offer_to_them_alone()
    {
        const string code = "marketplace.listing.verified.7d";
        var staff = await StaffAsync("Admin");

        await SucceededAsync(await staff.Client.PutAsJsonAsync(
            $"{Financial}/operations/catalog",
            new
            {
                code,
                name = "A week for verified sellers",
                description = "A week higher up in search.",
                category = "BoostedListing",
                subjectType = "MarketplaceListing",
                priceAmount = 5m,
                currency = "USD",
                durationDays = 7,
                placementKind = "Boost",
                priorityWeight = 1.5m,
                eligibility = new Dictionary<string, string> { ["MinimumAccessTier"] = "Verified" },
                activate = true
            },
            JsonOptions));

        (await IsOnOfferAsync(await MemberAsync())).Should().BeTrue();
        (await IsOnOfferAsync(await NewcomerAsync())).Should().BeFalse();

        async Task<bool> IsOnOfferAsync(Person person) =>
            (await IdentityApiClient.ReadDataAsync<List<Product>>(
                await person.Client.GetAsync($"{Financial}/catalog?subjectType=MarketplaceListing")))
            .Single(product => product.Code == code).IsAvailable;
    }

    // ── People ───────────────────────────────────────────────────────────────────────────────

    private async Task<(string Phone, Person Person)> NewcomerWithPhoneAsync()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();

        return (phone, SignedInAs(auth.User.Id, auth.Tokens.AccessToken));
    }

    /// <summary>Their identity is checked and approved. A session says what was true when it began, so they sign in again.</summary>
    private async Task<Person> PassACheckAsync(string phone, Person person)
    {
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);

        return await SignInAsync(phone);
    }

    // ── What an organisation offers ──────────────────────────────────────────────────────────

    private sealed record Work(Guid Id, Guid OrganizationId);

    private sealed record Membership(Guid OrganizationId, Guid TierId);

    private async Task<Work> WorkAsync(int? minimumAge)
    {
        var (organiser, organizationId) = await OrganizationAsync();
        var start = DateTimeOffset.UtcNow.AddDays(14);

        var created = await IdentityApiClient.ReadDataAsync<Opportunity>(
            await organiser.Client.PostAsJsonAsync(
                Opportunities,
                new
                {
                    organizationId,
                    title = "Foodbank stewards",
                    description = "Help us run the foodbank.",
                    cause = "Food poverty",
                    countryCode = "GB",
                    cityName = "London",
                    startsAt = start,
                    endsAt = start.AddHours(4),
                    minimumAge,
                    shifts = new[]
                    {
                        new { label = "Morning", startsAt = start, endsAt = start.AddHours(4), capacity = 2 }
                    },
                    publish = true
                },
                JsonOptions));

        return new Work(created.OpportunityId, organizationId);
    }

    /// <summary>A free membership that lets people in at once, if they have what it requires.</summary>
    private async Task<Membership> MembershipAsync()
    {
        var (organiser, organizationId) = await OrganizationAsync();

        var saved = await IdentityApiClient.ReadDataAsync<Programme>(
            await organiser.Client.PutAsJsonAsync(
                $"{Communities}/{organizationId}/membership",
                new
                {
                    summary = "Join us.",
                    visibility = "Public",
                    isOpen = true,
                    requiresApproval = false,
                    tiers = new[]
                    {
                        new
                        {
                            name = "Member",
                            description = "For people we know.",
                            billingPeriod = "Yearly",
                            requirements = new[] { new { label = "A verified account", kind = "Verification" } }
                        }
                    }
                },
                JsonOptions));

        return new Membership(organizationId, saved.Tiers.Single().TierId);
    }

    private async Task<(Person Organiser, Guid Id)> OrganizationAsync()
    {
        var organiser = await MemberAsync();

        var created = await IdentityApiClient.ReadDataAsync<Organization>(
            await organiser.Client.PostAsJsonAsync(
                Organizations,
                new
                {
                    name = $"Community Association {Guid.NewGuid():N}",
                    summary = "A body created by the integration suite.",
                    organizationTypeKey = "cultural-association",
                    countryCode = "GB",
                    cityName = "London"
                },
                JsonOptions));

        await SucceededAsync(await organiser.Client.PostAsJsonAsync(
            $"{Organizations}/{created.OrganizationId}/publish", new { }, JsonOptions));

        return (organiser, created.OrganizationId);
    }

    // ── What people do and read ──────────────────────────────────────────────────────────────

    private static Task<HttpResponseMessage> VolunteerAsync(Person person, Work work) =>
        person.Client.PostAsJsonAsync($"{Opportunities}/{work.Id}/applications", new { }, JsonOptions);

    private static Task<HttpResponseMessage> JoinAsync(Person person, Membership membership) =>
        person.Client.PostAsJsonAsync(
            $"{Communities}/{membership.OrganizationId}/memberships/applications",
            new { tierId = membership.TierId },
            JsonOptions);

    private static async Task<Opportunity> OpportunityAsync(Person reader, Work work) =>
        await IdentityApiClient.ReadDataAsync<Opportunity>(
            await reader.Client.GetAsync($"{Opportunities}/{work.Id}"));

    private static async Task<Opportunity> ListedAsync(Person reader, Work work) =>
        (await IdentityApiClient.ReadDataAsync<Listed>(
            await reader.Client.GetAsync($"{Opportunities}?organizationId={work.OrganizationId}")))
        .Items.Single();

    private static async Task ShouldReadAsync(Person reader, Membership membership, string myStatus, bool isMet)
    {
        var programme = await IdentityApiClient.ReadDataAsync<Programme>(
            await reader.Client.GetAsync($"{Communities}/{membership.OrganizationId}/membership"));

        programme.MyStatus.Should().Be(myStatus);
        programme.Tiers.Single().Requirements.Single().Should().Be(new Requirement("A verified account", isMet));
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, Refusal refusal)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);
        JsonSerializer.Deserialize<Refusal>(body, JsonOptions).Should().Be(refusal);
    }

    // ── Wire shapes, re-declared by hand ─────────────────────────────────────────────────────

    private sealed record Organization(Guid OrganizationId);

    private sealed record Opportunity(
        Guid OpportunityId, string MyApplicationStatus, bool CanApply, string? CannotApplyReason);

    private sealed record Listed(List<Opportunity> Items);

    private sealed record Programme(string MyStatus, List<Tier> Tiers);

    private sealed record Tier(Guid TierId, List<Requirement> Requirements);

    private sealed record Requirement(string Label, bool IsMet);

    private sealed record Product(string Code, bool IsAvailable);

    private sealed record Refusal(string Code, string Detail);
}
