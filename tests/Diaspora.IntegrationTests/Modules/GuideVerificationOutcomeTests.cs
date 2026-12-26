using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Guides;
using Diaspora.Modules.Guides.Contracts.V1.Responses;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A guide that is checked more than once — 24 Dec 2026.
/// <para>
/// Asking again used to take the badge off at once, and any answer but a whole approval left the guide without one,
/// although the check that gave it still stood. Who is told how a check stands is in
/// <see cref="GuideVerificationDisclosureTests"/>.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class GuideVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Root = "/api/v1/guides";

    public GuideVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(StillOpen, false)]
    [InlineData(StillOpen, true)]
    [InlineData(Refused, false)]
    [InlineData(Refused, true)]
    [InlineData(PartlyApproved, false)]
    public async Task A_second_check_takes_nothing_from_the_first(string second, bool heardLast) =>
        await TheFirstCheckStandsAsync(await PageAsync(), second, heardLast);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_badge_goes_with_the_last_of_two_checks(bool firstGoesFirst) =>
        await TheLastCheckTakesTheBadgeAsync(await PageAsync(), firstGoesFirst);

    [Fact]
    public async Task The_order_of_the_news_changes_nothing() =>
        await TheOrderOfTheNewsChangesNothingAsync(await PageAsync());

    [Fact]
    public async Task The_reviewer_of_a_second_check_is_answered_through_the_page() =>
        await TheReviewerOfASecondCheckIsAnsweredAsync(await PageAsync());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_decided_while_a_guide_is_deleted_counts(bool isApproval)
    {
        var page = await PageAsync();

        await ADeletedPageHearsOfItsCheckAsync(page, $"{Root}/{page.Id}", isApproval, "undelete");
    }

    /// <summary>A decision can be lost on its way here. The guide must not wait for it for ever.</summary>
    [Fact]
    public async Task A_decision_nobody_heard_is_repaired_by_asking_again()
    {
        var page = await PageAsync();
        var unheard = await AskAboutAsync(page);
        await DecideUnheardAsync(unheard);

        var asked = await AskAboutAsync(page);
        asked.Should().NotBe(unheard);
        await DecideAsync(asked, Approve);

        (await page.IsVerified()).Should().BeTrue();
    }

    /// <summary>
    /// Approved while the author's account was going, and heard of once it had gone (24 Dec 2026). The check stands and
    /// its news names the guide, which stays because somebody else wrote a line of it.
    /// </summary>
    [Fact]
    public async Task A_guide_whose_author_is_erased_gets_no_badge_afterwards()
    {
        var page = await PageAsync();
        await AddALineAsync(page, await MemberAsync());
        var asked = await AskAboutAsync(page);

        await DecideAsync(asked, Approve, meanwhile: () =>
            Factory.EraseModuleAsync(GuidesModuleMetadata.Name, page.Owner.Id));

        (await page.IsVerified()).Should().BeFalse();
    }

    private async Task<CheckedPage> PageAsync()
    {
        var author = await MemberAsync();
        var guide = (await GuideVerificationDisclosureTests.PublishAsync(author.Client)).GuideId;

        return new CheckedPage(
            guide,
            author,
            document => author.Client.PostAsJsonAsync(
                $"{Root}/{guide}/verification", new { evidence = new[] { new { mediaId = document } } }, JsonOptions),
            async () => (await IdentityApiClient.ReadDataAsync<GuideResponse>(
                await SignedOut().Client.GetAsync($"{Root}/{guide}"))).TrustMark.State == "Verified");
    }

    /// <summary>Somebody suggests a line, and the author takes it.</summary>
    private static async Task AddALineAsync(CheckedPage page, Person reader)
    {
        var suggestion = await IdentityApiClient.ReadDataAsync<GuideSuggestionResponse>(
            await reader.Client.PostAsJsonAsync(
                $"{Root}/{page.Id}/suggestions",
                new { proposedContent = "Bring a utility bill.", rationale = "Readers ask." },
                JsonOptions));

        await SucceededAsync(await page.Owner.Client.PostAsJsonAsync(
            $"{Root}/suggestions/{suggestion.SuggestionId}/decision",
            new { accept = true, note = "Thank you." },
            JsonOptions));
    }
}
