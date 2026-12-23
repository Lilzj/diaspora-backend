using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// An author who asks for their account to be deleted is told it is hidden straight away. The guides they wrote
/// alone go with the account thirty days later, so nobody finds them from the moment they ask (23 Dec 2026). One
/// that somebody else had a part in stays.
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class GuidesHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/guides";

    public GuidesHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_guide_they_wrote_alone_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var author = await MemberAsync();
        var reader = await MemberAsync();

        var inTheCountry = await InCountryAsync(reader.Client, Country, "guides");

        var words = Words("lagoon");
        var guide = await GuideAsync(author, $"Fishing in the {words}");
        var address = await SlugAsync(reader.Client, $"{Root}/{guide}");
        await DataAsync(await reader.Client.PutAsJsonAsync($"{Root}/{guide}/bookmark", new { }, JsonOptions));
        await OpenThePageOfTheCountryAsync(guide);

        // The page about a country is put together once and kept for minutes, so it is read before they ask.
        await HiddenWhileWaitingAsync(author, new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Lists(reader.Client, $"{Root}?query={words}", guide),
            ["the newest"] = Lists(reader.Client, $"{Root}/latest?countryCode={Country}&limit=50", guide),
            ["those of the country"] = Lists(reader.Client, $"{Root}/countries/{Country}?limit=50", guide),
            ["those of a category"] = Lists(
                reader.Client, $"{Root}/categories/getting-started/guides?countryCode={Country}&limit=50", guide),
            ["what the author wrote"] = Lists(reader.Client, $"{Root}/authors/{author.Id}", guide),
            ["what somebody saved"] = Lists(reader.Client, $"{Root}/bookmarked", guide),
            ["the page about the country"] = Says(
                reader.Client, $"/api/v1/knowledge/countries/{Country}", words),
            ["the search for knowledge"] = Says(
                reader.Client, $"/api/v1/knowledge/search?q={words}&countryCode={Country}", $"in the {words}"),
            ["the number in the country"] = Above(
                inTheCountry, () => InCountryAsync(reader.Client, Country, "guides")),
            ["the guide"] = Opens(reader.Client, $"{Root}/{guide}"),
            ["the guide by its address"] = Opens(reader.Client, $"{Root}/slug/{address}"),
            ["what it said before"] = Opens(reader.Client, $"{Root}/{guide}/versions")
        });
    }

    /// <summary>What somebody else put into it is theirs, so the erasure keeps the guide without its author.</summary>
    [Fact]
    public async Task A_guide_that_somebody_else_had_a_part_in_stays()
    {
        var author = await MemberAsync();
        var helper = await MemberAsync();
        var reader = await MemberAsync();

        var words = Words("reef");
        var guide = await GuideAsync(author, $"Diving at the {words}");
        var suggestion = (await PostAsync(helper, $"{Root}/{guide}/suggestions", new
        {
            proposedContent = "Take a light with you.",
            rationale = "It gets dark at six."
        })).GetProperty("suggestionId").GetGuid();

        await PostAsync(author, $"{Root}/suggestions/{suggestion}/decision", new { accept = true });
        await AskToBeDeletedAsync(author);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Lists(reader.Client, $"{Root}?query={words}", guide),
            ["the guide"] = Opens(reader.Client, $"{Root}/{guide}")
        }, 1)).Should().BeEmpty("it is not the author's alone");
    }

    [Fact]
    public async Task Staff_still_open_the_guide()
    {
        var author = await MemberAsync();
        var staff = await StaffAsync();

        var guide = await GuideAsync(author, $"Renting a {Words("boat")}");

        await AskToBeDeletedAsync(author);

        (await Opens(staff.Client, $"{Root}/{guide}")()).Should().Be(1);
    }

    /// <summary>
    /// A link that says more than "not found" would tell a stranger that somebody is leaving, and nobody would
    /// read what is suggested there.
    /// </summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_something_that_was_never_there()
    {
        var author = await MemberAsync();
        var reader = await MemberAsync();

        var guide = await GuideAsync(author, $"Walking the {Words("ridge")}");

        await AskToBeDeletedAsync(author);

        await AnswersAsForNothingAsync(reader.Client, Root + "/{0}", guide);
        await AnswersAsForNothingAsync(reader.Client, Root + "/{0}/versions", guide);

        (await reader.Client.PostAsJsonAsync(
                $"{Root}/{guide}/suggestions", new { proposedContent = "Start before sunrise." }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
