using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.Notifications.Application.Delivery;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Handing a community over, over HTTP: its owner asks somebody who helps to run it, and nothing changes until
/// they say yes.
/// <para>
/// An offer runs out after fourteen days, and until 23 Dec 2026 it was easy to miss. Its email went to nobody
/// whose email was switched off, which is how everybody starts, and its owner could not see whether it was
/// still open or what had come of it.
/// </para>
/// <para>
/// <see cref="OrganizationOwnershipTests"/> is the same for an organization, which is another module.
/// </para>
/// </summary>
public sealed class CommunityOwnershipTests : IdentityTestBase<EmailRecordingWebApplicationFactory>
{
    private const string Root = "/api/v1/communities";

    private const string OnlyTheOwner = "communities.community.ownership.only-owner";
    private const string AlreadyOpen = "communities.community.ownership.already-open";
    private const string AlreadyAnswered = "communities.community.ownership.already-answered";
    private const string RanOut = "communities.community.ownership.expired";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityOwnershipTests(EmailRecordingWebApplicationFactory factory) : base(factory) { }

    // ── It reaches them ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_with_email_switched_off_is_still_written_to_and_once_a_day_at_most()
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync(owner);
        var helper = await HelperAsync(owner, community);

        // What signing up sends goes out first, and leaves them the settings everybody starts with.
        await DeliverAsync();
        (await EmailIsOnAsync(helper)).Should().BeFalse();

        await OfferAsync(owner, community, helper);
        await DeliverAsync();

        var email = OffersMailedTo(helper, community).Should().ContainSingle().Subject;
        email.Subject.Should().Be($"You have been asked to take over {community.Name}");
        email.Body.Should().Contain("You can accept or turn it down, and the offer runs out on ");

        // Taken back and made again, as often as the owner likes. The first one leads to whichever stands.
        await SucceedsAsync(await owner.Client.DeleteAsync(Offers(community)));
        await OfferAsync(owner, community, helper);
        await DeliverAsync();

        OffersMailedTo(helper, community).Should().ContainSingle();
        (await NoticesAsync(helper, community, email.Subject)).Should().Be(1);

        // Another day it is news again.
        await SucceedsAsync(await owner.Client.DeleteAsync(Offers(community)));
        await OfferAsync(owner, community, helper);
        Factory.Clock.MoveTo(DateTimeOffset.UtcNow.AddHours(25));
        await DeliverAsync();

        OffersMailedTo(helper, community).Should().HaveCount(2);
    }

    // ── What the owner can see of it ────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_owner_reads_whom_they_asked_and_what_came_of_it()
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync(owner);
        var helper = await HelperAsync(owner, community);

        (await LatestAsync(owner, community)).Should().BeNull("nobody has been asked");

        var first = await OfferAsync(owner, community, helper, "You know everybody here.");

        var open = (await LatestAsync(owner, community))!.Value;
        open.GetProperty("id").GetGuid().Should().Be(first);
        open.GetProperty("status").GetString().Should().Be("Offered");
        open.GetProperty("offeredTo").GetGuid().Should().Be(helper.Id);
        open.GetProperty("offeredToName").GetString().Should().NotBeNullOrWhiteSpace();
        open.GetProperty("message").GetString().Should().Be("You know everybody here.");
        (open.GetProperty("expiresAt").GetDateTimeOffset() - open.GetProperty("offeredAt").GetDateTimeOffset())
            .Should().Be(TimeSpan.FromDays(14));
        Answered(open).Should().BeFalse();

        await SucceedsAsync(await AnswerAsync(helper, first, accept: false, "I am moving away in March."));

        var declined = (await LatestAsync(owner, community))!.Value;
        declined.GetProperty("status").GetString().Should().Be("Declined");
        declined.GetProperty("declineReason").GetString().Should().Be("I am moving away in March.");
        Answered(declined).Should().BeTrue();

        // Asked again at once, and then taken back, which leaves nothing to know about.
        await OfferAsync(owner, community, helper);
        (await LatestAsync(owner, community))!.Value.GetProperty("status").GetString().Should().Be("Offered");

        await SucceedsAsync(await owner.Client.DeleteAsync(Offers(community)));
        (await LatestAsync(owner, community)).Should().BeNull();
    }

    [Fact]
    public async Task Nobody_else_reads_it_and_whoever_was_asked_has_a_list_of_their_own()
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync(owner);
        var helper = await HelperAsync(owner, community);
        var administrator = await HelperAsync(owner, community, "Administrator");
        var stranger = await PersonAsync();

        var offer = await OfferAsync(owner, community, helper);

        foreach (var person in new[] { helper, administrator, stranger })
        {
            await RefusedAsync(
                await person.Client.GetAsync($"{Offers(community)}/latest"), HttpStatusCode.Forbidden, OnlyTheOwner);
        }

        using var nobody = Factory.CreateClient();
        (await nobody.GetAsync($"{Offers(community)}/latest")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await MineAsync(helper)).Should().Equal(offer);
        (await MineAsync(administrator)).Should().BeEmpty();
    }

    // ── How it ends ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_who_accepts_owns_the_community_and_whoever_asked_no_longer_does()
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync(owner);
        var helper = await HelperAsync(owner, community);

        var offer = await OfferAsync(owner, community, helper);
        (await OwnersAsync(community)).Should().Equal(owner.Id);

        await SucceedsAsync(await AnswerAsync(helper, offer, accept: true));

        (await OwnersAsync(community)).Should().Equal(helper.Id);
        (await MineAsync(helper)).Should().BeEmpty();
        (await LatestAsync(helper, community)).Should().BeNull("it is how they came to own it");
        await RefusedAsync(
            await owner.Client.GetAsync($"{Offers(community)}/latest"), HttpStatusCode.Forbidden, OnlyTheOwner);

        await RefusedAsync(await AnswerAsync(helper, offer, accept: false), HttpStatusCode.Conflict, AlreadyAnswered);
    }

    /// <summary>
    /// The sweep that marks it comes past once an hour in production. Until then it can neither be answered
    /// nor stand in the way.
    /// </summary>
    [Fact]
    public async Task An_offer_that_ran_out_says_so_at_once_and_is_not_in_the_way_of_the_next()
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync(owner);
        var helper = await HelperAsync(owner, community);

        var first = await OfferAsync(owner, community, helper);
        await RefusedAsync(await TryOfferAsync(owner, community, helper), HttpStatusCode.Conflict, AlreadyOpen);

        await RunOutAsync(first);

        var expired = (await LatestAsync(owner, community))!.Value;
        expired.GetProperty("status").GetString().Should().Be("Expired");
        Answered(expired).Should().BeFalse();
        (await MineAsync(helper)).Should().BeEmpty();
        await RefusedAsync(await AnswerAsync(helper, first, accept: true), HttpStatusCode.Conflict, RanOut);

        var second = await OfferAsync(owner, community, helper);

        (await StoredAsync(community)).Should().BeEquivalentTo([(first, "Expired"), (second, "Offered")]);
        (await MineAsync(helper)).Should().Equal(second);
    }

    // ── What only the database can hold ─────────────────────────────────────────────────────────

    /// <summary>
    /// Two requests at the same moment both find nothing open. Here the second is written straight to the
    /// table, as if it had looked before the first was there.
    /// </summary>
    [Fact]
    public async Task A_community_has_one_open_offer_at_most()
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync(owner);
        var helper = await HelperAsync(owner, community);
        var other = await HelperAsync(owner, community);

        var first = await OfferAsync(owner, community, helper);

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        db.Set<CommunityOwnershipTransfer>().Add(CommunityOwnershipTransfer.Offer(
            CommunityOwnershipTransferId.New(),
            await db.Set<CommunityAggregate>().SingleAsync(row => row.Id == community.Id),
            UserId.From(owner.Id),
            UserId.From(other.Id),
            message: null,
            DateTimeOffset.UtcNow,
            expiryDays: 14).Value);

        await FluentActions.Awaiting(() => db.SaveChangesAsync()).Should().ThrowAsync<DuplicateRecordException>();

        (await StoredAsync(community)).Should().Equal((first, "Offered"));
    }

    /// <summary>Both start from an offer that is open, and neither can see what the other has not saved yet.</summary>
    [Fact]
    public async Task An_offer_taken_back_while_they_accept_hands_nothing_over()
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync(owner);
        var helper = await HelperAsync(owner, community);
        var offer = CommunityOwnershipTransferId.From(await OfferAsync(owner, community, helper));

        using var accepting = Factory.Services.CreateScope();
        var theirs = accepting.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        var accepted = await theirs.Set<CommunityOwnershipTransfer>().SingleAsync(row => row.Id == offer);
        var memberships = await theirs.Set<CommunityMembership>()
            .Where(row => row.CommunityId == community.Id).ToListAsync();

        accepted.Accept(DateTimeOffset.UtcNow, community.Name).IsSuccess.Should().BeTrue();
        memberships.Single(row => row.MemberId.Value == owner.Id).StepDownAsOwner().IsSuccess.Should().BeTrue();
        memberships.Single(row => row.MemberId.Value == helper.Id).AppointOwner().IsSuccess.Should().BeTrue();

        await SucceedsAsync(await owner.Client.DeleteAsync(Offers(community)));

        await FluentActions.Awaiting(() => theirs.SaveChangesAsync())
            .Should().ThrowAsync<ConcurrencyConflictException>();

        (await OwnersAsync(community)).Should().Equal(owner.Id);
        (await StoredAsync(community)).Should().Equal((offer.Value, "Withdrawn"));
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, string Email, HttpClient Client);

    private sealed record CommunityRef(CommunityId Id, string Slug, string Name);

    private static string Offers(CommunityRef community) => $"{Root}/{community.Slug}/ownership-offers";

    private async Task<Person> PersonAsync()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, EmailFor(phone), client);
    }

    /// <summary>One that staff have opened, so that anybody can join it.</summary>
    private async Task<CommunityRef> CommunityAsync(Person owner)
    {
        var name = $"Nigerians in Leeds {Guid.NewGuid():N}";

        var id = CommunityId.From((await DataAsync(await owner.Client.PostAsJsonAsync(
                Root,
                new { name, type = "NationalDiaspora", visibility = "Public", originCountryCode = "NG" },
                JsonOptions)))
            .GetProperty("communityId").GetGuid());

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        var community = await db.Set<CommunityAggregate>().SingleAsync(row => row.Id == id);
        community.Open().IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();

        return new CommunityRef(id, community.Slug.Value, name);
    }

    /// <summary>
    /// Somebody who can be asked: they help to run the community, and its members can see that they belong.
    /// </summary>
    private async Task<Person> HelperAsync(Person owner, CommunityRef community, string role = "Moderator")
    {
        var person = await PersonAsync();
        var membership = $"{Root}/{community.Slug}/membership";

        await SucceedsAsync(await person.Client.PostAsJsonAsync(membership, new { action = "join" }, JsonOptions));
        await SucceedsAsync(await person.Client.PutAsJsonAsync(
            $"{membership}/visibility", new { visibility = "CommunityOnly" }, JsonOptions));
        await SucceedsAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/{community.Slug}/members/{person.Id}/roles", new { role, granted = true }, JsonOptions));

        return person;
    }

    private static Task<HttpResponseMessage> TryOfferAsync(
        Person owner, CommunityRef community, Person helper, string? message = null) =>
        owner.Client.PostAsJsonAsync(Offers(community), new { userId = helper.Id, message }, JsonOptions);

    private static async Task<Guid> OfferAsync(
        Person owner, CommunityRef community, Person helper, string? message = null)
    {
        var offer = await DataAsync(await TryOfferAsync(owner, community, helper, message));

        offer.GetProperty("status").GetString().Should().Be("Offered");

        return offer.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> AnswerAsync(
        Person person, Guid offer, bool accept, string? reason = null) =>
        person.Client.PostAsJsonAsync(
            $"{Root}/ownership-offers/{offer}/decision", new { accept, reason }, JsonOptions);

    /// <summary>What the owner is shown, or null when there is nothing for them to know.</summary>
    private static async Task<JsonElement?> LatestAsync(Person owner, CommunityRef community)
    {
        var offer = await DataAsync(await owner.Client.GetAsync($"{Offers(community)}/latest"));

        return offer.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : offer;
    }

    private static bool Answered(JsonElement offer) =>
        offer.TryGetProperty("answeredAt", out var at) && at.ValueKind != JsonValueKind.Null;

    private static async Task<IEnumerable<Guid>> MineAsync(Person person) =>
        (await DataAsync(await person.Client.GetAsync($"{Root}/ownership-offers/mine")))
            .EnumerateArray().Select(offer => offer.GetProperty("id").GetGuid());

    private async Task RunOutAsync(Guid offer)
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<CommunityOwnershipTransfer>()
            .Where(row => row.Id == CommunityOwnershipTransferId.From(offer))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    private Task<List<(Guid, string)>> StoredAsync(CommunityRef community) =>
        Factory.ReadAsync(async db => (await db.Set<CommunityOwnershipTransfer>().AsNoTracking()
                .Where(row => row.CommunityId == community.Id)
                .ToListAsync())
            .ConvertAll(row => (row.Id.Value, row.Status.ToString())));

    private Task<List<Guid>> OwnersAsync(CommunityRef community) =>
        Factory.ReadAsync(async db => (await db.Set<CommunityMembership>().AsNoTracking()
                .Where(row => row.CommunityId == community.Id)
                .ToListAsync())
            .Where(row => row.Holds(CommunityMembershipRole.Owner))
            .Select(row => row.MemberId.Value)
            .ToList());

    private Task<bool> EmailIsOnAsync(Person person) =>
        Factory.ReadAsync(async db => (await db.Set<NotificationPreference>().AsNoTracking()
                .SingleAsync(row => row.UserId == UserId.From(person.Id)))
            .IsChannelEnabled(NotificationChannelKind.Email));

    private IReadOnlyList<EmailMessage> OffersMailedTo(Person person, CommunityRef community) =>
    [
        .. Factory.Emails.To(person.Email)
            .Where(email => email.Route == $"/community/{community.Slug}/ownership")
    ];

    /// <summary>How many notices about this community, under this title, are in their inbox.</summary>
    private static async Task<int> NoticesAsync(Person person, CommunityRef community, string title)
    {
        var about = community.Id.Value.ToString();
        var inbox = await DataAsync(await person.Client.GetAsync("/api/v1/notifications?take=50"));

        return inbox.GetProperty("items").EnumerateArray().Count(item =>
            item.GetProperty("title").GetString() == title && item.GetProperty("entityId").GetString() == about);
    }

    private async Task DeliverAsync()
    {
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>().RunAsync(batchSize: 500);
    }

    private static async Task SucceedsAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: "
            + await response.Content.ReadAsStringAsync());

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);

        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        await SucceedsAsync(response);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
