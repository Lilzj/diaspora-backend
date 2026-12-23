using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What other modules keep about a member and their things: the public trust profile, the countries they lived
/// in, and the copies that suggestions are made from. Out of sight from the moment they ask for their account to
/// be deleted, like what it is about (23 Dec 2026).
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class TracesHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Suggestions = "/api/v1/recommendations";
    private const string ThingsForSale = $"{Suggestions}/marketplace?country={Country}&limit=50";
    private const string Popular = $"{Suggestions}/trending?type=MarketplaceListing&country={Country}&limit=50";

    private static readonly TestStreet Street = new(-4.6271, 55.4616);

    public TracesHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task What_is_said_about_them_is_out_of_sight_while_they_wait()
    {
        var member = await MemberAsync();
        var reader = await MemberAsync();

        await PostAsync(member, "/api/v1/location/me/countries", new
        {
            countryCode = Country,
            arrivedOn = new DateOnly(2014, 3, 1),
            role = "Worker"
        });
        await Factory.DrainOutboxAsync();

        var countries = $"/api/v1/location/users/{member.Id}/countries";

        await HiddenWhileWaitingAsync(member, new Dictionary<string, Func<Task<int>>>
        {
            ["their trust profile"] = Opens(reader.Client, $"/api/v1/trust/profiles/{member.Id}"),
            ["where they lived"] = Says(reader.Client, countries, "2014-03-01")
        });

        await AskToBeDeletedAsync(member);

        await AnswersAsForNothingAsync(reader.Client, "/api/v1/trust/profiles/{0}", member.Id);
        await AnswersAsForNothingAsync(reader.Client, "/api/v1/location/users/{0}/countries", member.Id);
    }

    /// <summary>
    /// Suggestions are made from a copy of the name, the picture and the address, and a page that was put
    /// together before they asked is kept for a while. Neither shows it.
    /// </summary>
    [Fact]
    public async Task What_they_put_up_is_not_suggested_while_they_wait()
    {
        var member = await MemberAsync();
        var reader = await MemberAsync();

        var (_, item) = await ItemAsync(member, Words("kayak"), Street);
        var gathering = await EventAsync(member, Words("regatta"), Street);
        await Factory.DrainOutboxAsync();

        await HiddenWhileWaitingAsync(member, SuggestedTo(reader));

        await AskToBeDeletedAsync(member);

        (await OtherThanAsync(SuggestedTo(await MemberAsync()), 0))
            .Should().BeEmpty("somebody who asks for the first time gets a page that is made now");

        Dictionary<string, Func<Task<int>>> SuggestedTo(WaitingTestMember somebody) => new()
        {
            ["things for sale"] = Lists(somebody.Client, ThingsForSale, item),
            ["events"] = Lists(somebody.Client, $"{Suggestions}/events?country={Country}&limit=50", gathering),
            ["what is popular"] = Lists(somebody.Client, Popular, item)
        };
    }

    /// <summary>Somebody new is suggested what is popular. Whoever has a history gets theirs another way.</summary>
    [Fact]
    public async Task Nor_is_it_suggested_to_somebody_with_a_history()
    {
        var member = await MemberAsync();
        var (_, item) = await ItemAsync(member, Words("canoe"), Street);
        await Factory.DrainOutboxAsync();

        // Somebody else each time, because a page that is made is kept for a while.
        (await SuggestedAsync()).Should().BeTrue("everybody could see it");

        await AskToBeDeletedAsync(member);
        (await SuggestedAsync()).Should().BeFalse("they were told their account is hidden straight away");

        await SignInAgainAsync(member);
        (await SuggestedAsync()).Should().BeTrue("signing in takes the deletion back");

        async Task<bool> SuggestedAsync()
        {
            var reader = await MemberAsync();
            var looked = new { kind = "Viewed", key = "bicycles", keyKind = "Category", countryCode = Country };
            await PostAsync(reader, $"{Suggestions}/signals", new { signals = Enumerable.Repeat(looked, 5) });
            await PostAsync(reader, $"{Suggestions}/profile/refresh");

            var page = await GetAsync(reader.Client, ThingsForSale);
            page.GetProperty("isColdStart").GetBoolean().Should().BeFalse();

            return page.GetRawText().Contains(item.ToString(), StringComparison.Ordinal);
        }
    }

    /// <summary>A copy that does not say whose it is belongs to nobody who is leaving.</summary>
    [Fact]
    public async Task What_no_owner_is_known_of_is_still_suggested_while_somebody_waits()
    {
        var member = await MemberAsync();
        var leaving = await MemberAsync();

        var (_, item) = await ItemAsync(member, Words("dinghy"), Street);
        await Factory.DrainOutboxAsync();
        await Factory.ReadAsync(async db =>
        {
            var copy = await db.Set<RecommendationCandidate>().SingleAsync(row => row.Target.TargetId == item);
            db.Entry(copy).Property(row => row.OwnerUserId).CurrentValue = null;

            return await db.SaveChangesAsync();
        });

        await AskToBeDeletedAsync(leaving);

        var reader = await MemberAsync();
        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["things for sale"] = Lists(reader.Client, ThingsForSale, item),
            ["what is popular"] = Lists(reader.Client, Popular, item)
        }, 1)).Should().BeEmpty();
    }

    [Fact]
    public async Task Staff_still_open_the_trust_profile()
    {
        var member = await MemberAsync();
        var staff = await StaffAsync();

        await Factory.DrainOutboxAsync();
        await AskToBeDeletedAsync(member);

        (await Opens(staff.Client, $"/api/v1/trust/profiles/{member.Id}")()).Should().Be(1);
    }
}
