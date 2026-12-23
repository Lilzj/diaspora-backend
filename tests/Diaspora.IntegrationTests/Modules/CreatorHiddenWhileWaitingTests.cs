using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Creator.Domain.Activity;
using Diaspora.Modules.Creator.Domain.Challenges;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Identifiers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A creator who asks for their account to be deleted is told it is hidden straight away. Their page, their line
/// in the directory and their place on the boards go with the account thirty days later, so nobody finds them
/// from the moment they ask (23 Dec 2026).
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class CreatorHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/creators";

    public CreatorHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_creator_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var member = await MemberAsync();
        var reader = await MemberAsync();

        var words = Words("weaver");
        var creator = await CreatorAsync(member, $"I am a {words}.");
        await ActiveInAsync(member, creator, "KM");
        var challenge = await BeginAChallengeAsync(member, creator);

        await HiddenWhileWaitingAsync(member, new Dictionary<string, Func<Task<int>>>
        {
            ["the directory"] = Lists(reader.Client, $"{Root}?query={words}", creator),
            ["the board of a country"] = Lists(
                reader.Client, $"{Root}/leaderboard?scope=country&country=KM&period=AllTime", creator),
            ["the board of a challenge"] = Lists(
                reader.Client, $"/api/v1/challenges/{challenge}/leaderboard", creator),
            ["their page"] = Opens(reader.Client, $"{Root}/{creator}"),
            ["their page by who they are"] = Opens(reader.Client, $"{Root}/by-user/{member.Id}"),
            ["their reputation"] = Opens(reader.Client, $"{Root}/{creator}/reputation")
        });
    }

    /// <summary>A link that says more than "not found" would tell a stranger that somebody is leaving.</summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_somebody_who_was_never_there()
    {
        var member = await MemberAsync();
        var reader = await MemberAsync();

        var creator = await CreatorAsync(member, "I bake.");

        await AskToBeDeletedAsync(member);

        await AnswersAsForNothingAsync(reader.Client, Root + "/{0}", creator);
        await AnswersAsForNothingAsync(reader.Client, Root + "/{0}/reputation", creator);
        await AnswersAsForNothingAsync(reader.Client, Root + "/by-user/{0}", member.Id);
    }

    /// <summary>Something they did, without which they are in no directory and on no board.</summary>
    private async Task ActiveInAsync(WaitingTestMember member, Guid creator, string country) =>
        await Factory.ReadAsync(async db =>
        {
            var page = await db.Set<CreatorProfile>().SingleAsync(row => row.Id == CreatorId.From(creator));
            page.RecordActivity("guide.published", weight: 5, DateTimeOffset.UtcNow);

            db.Set<CreatorActivityEntry>().Add(CreatorActivityEntry.Record(
                CreatorActivityEntryId.New(),
                CreatorId.From(creator),
                member.Id,
                "guide.published",
                weight: 5,
                $"guide.published:{Guid.NewGuid()}",
                DateTimeOffset.UtcNow.AddHours(-1),
                countryCode: country));

            return await db.SaveChangesAsync();
        });

    /// <summary>Joined and begun: who only joined has no score, and no place on the board.</summary>
    private async Task<Guid> BeginAChallengeAsync(WaitingTestMember member, Guid creator)
    {
        const string challenges = "/api/v1/challenges";

        var challenge = (await GetAsync(member.Client, $"{challenges}?state=open")).EnumerateArray()
            .First().GetProperty("challengeId").GetGuid();

        await PostAsync(member, $"{challenges}/{challenge}/join");

        await Factory.ReadAsync(async db =>
        {
            var begun = await db.Set<CreatorChallenge>()
                .SingleAsync(row => row.Id == CreatorChallengeId.From(challenge));
            var attempt = await db.Set<CreatorChallengeEnrollment>()
                .SingleAsync(row => row.ChallengeId == begun.Id && row.CreatorId == CreatorId.From(creator));

            attempt.RecordActivity(
                begun, begun.Tasks[0].ActionType, occurrences: 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

            return await db.SaveChangesAsync();
        });

        return challenge;
    }
}
