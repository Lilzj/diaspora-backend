using Diaspora.IntegrationTests.Common;
using FluentAssertions;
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

        const string suggestions = "/api/v1/recommendations";

        await HiddenWhileWaitingAsync(member, new Dictionary<string, Func<Task<int>>>
        {
            ["things for sale"] = Lists(
                reader.Client, $"{suggestions}/marketplace?country={Country}&limit=50", item),
            ["events"] = Lists(reader.Client, $"{suggestions}/events?country={Country}&limit=50", gathering),
            ["what is popular"] = Lists(
                reader.Client, $"{suggestions}/trending?type=MarketplaceListing&country={Country}&limit=50", item)
        });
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
