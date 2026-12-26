using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Policies;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Integration;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.CommentThreadTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Somebody who asks for their account to be deleted is told it is hidden straight away. What they wrote goes
/// with the account thirty days later, so nobody reads it from the moment they ask (23 Dec 2026). What others
/// wrote beneath it stays where the erasure leaves it.
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/community";

    private static readonly TestStreet Street = new(-4.6247, 55.4594);

    public CommunityHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task What_they_wrote_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var author = await MemberAsync();
        var reader = await MemberAsync();

        var inTheCountry = await InCountryAsync(reader.Client, Country, "updates");

        var tag = Words("harbour");
        var post = await UpdateAsync(author, $"The harbour road is closed. #{tag}", Street);
        await PostAsync(reader, $"{Root}/bookmarks", new { contentType = "post", contentId = post });
        await SayAsync(reader, post, "Thank you, I took the other road.");

        await HiddenWhileWaitingAsync(author, new Dictionary<string, Func<Task<int>>>
        {
            ["what is near"] = Lists(reader.Client, $"{Root}/feeds/nearby?{Street.Near}", post),
            ["what is new in the country"] = Lists(
                reader.Client, $"{Root}/feeds/country?countryCode={Country}&limit=50", post),
            ["what they wrote"] = Lists(reader.Client, $"{Root}/feeds/contributor?subjectId={author.Id}", post),
            ["what has the tag"] = Lists(reader.Client, $"{Root}/feeds/hashtag?hashtag={tag}", post),
            ["what somebody saved"] = Says(reader.Client, $"{Root}/feeds/saved", tag),
            ["the map"] = Lists(
                reader.Client, $"/api/v1/location/nearby?{Street.Near}&resourceTypes=updates", post),
            ["the number in the country"] = Above(
                inTheCountry, () => InCountryAsync(reader.Client, Country, "updates")),
            ["the post"] = Opens(reader.Client, $"{Root}/posts/{post}"),
            ["what it said before"] = Opens(reader.Client, $"{Root}/posts/{post}/revisions"),
            ["what others wrote under it"] = Says(
                reader.Client, $"{Root}/posts/{post}/comments", "I took the other road")
        });
    }

    /// <summary>
    /// A comment with nothing of anybody else's beneath it goes. One that somebody answered keeps its place, and
    /// says nothing.
    /// </summary>
    [Fact]
    public async Task What_they_said_under_somebody_elses_post_is_out_of_the_thread_and_out_of_its_number()
    {
        var author = await MemberAsync();
        var leaving = await MemberAsync();
        var other = await MemberAsync();

        var post = await UpdateAsync(author, "Is the market open on Friday?", Street);
        var unanswered = await SayAsync(leaving, post, "Only in the morning.");
        var question = await SayAsync(leaving, post, "Which market do you mean?");
        await AnswerAsync(other, question, "The one by the harbour.");
        await AnswerAsync(leaving, question, "That one is always open.");

        var thread = $"{Root}/posts/{post}/comments";

        async Task<int> NumberAsync() =>
            (await GetAsync(other.Client, thread)).GetProperty("totalCount").GetInt32();
        async Task<int> OnTheCardAsync() =>
            (await GetAsync(other.Client, $"{Root}/posts/{post}")).GetProperty("commentCount").GetInt32();
        async Task<int> BeneathAsync() =>
            (await GetAsync(other.Client, thread)).GetProperty("comments").EnumerateArray()
            .Single(comment => comment.GetProperty("commentId").GetGuid() == question)
            .GetProperty("replyCount").GetInt32();

        await HiddenWhileWaitingAsync(leaving, new Dictionary<string, Func<Task<int>>>
        {
            ["the comment nobody answered"] = Says(other.Client, thread, "Only in the morning."),
            ["the comment somebody answered"] = Says(other.Client, thread, "Which market do you mean?"),
            ["their own answer beneath it"] = Says(other.Client, thread, "That one is always open."),
            ["the number under the post"] = async () => (await NumberAsync() - 2) / 2,
            ["the number on the card"] = async () => (await OnTheCardAsync() - 2) / 2,
            ["the number of answers"] = async () => await BeneathAsync() - 1
        });

        await AskToBeDeletedAsync(leaving);

        (await Says(other.Client, thread, "The one by the harbour.")()).Should().Be(1, "somebody else wrote it");

        foreach (var comment in (Guid[])[unanswered, question])
        {
            await RefusesAsForNothingAsync(
                other.Client, HttpMethod.Post, Root + "/comments/{0}/replies", comment, new { body = "Which one?" });
        }
    }

    /// <summary>
    /// The same however far down it was said (24 Dec 2026): it keeps its place while somebody else's answer is beneath
    /// it, and is out of the thread otherwise.
    /// </summary>
    [Fact]
    public async Task What_they_answered_further_down_keeps_its_place_only_for_what_others_said_beneath_it()
    {
        var author = await MemberAsync();
        var leaving = await MemberAsync();
        var other = await MemberAsync();

        var post = await UpdateAsync(author, "Is the market open on Friday?", Street);
        var one = await CommentUnderAsync(other.Client, post, "one");
        var two = await AnswerToAsync(leaving.Client, one, "two");
        var three = await AnswerToAsync(leaving.Client, two, "three");
        var four = await AnswerToAsync(other.Client, three, "four");
        await AnswerToAsync(leaving.Client, four, "five");

        string[] whole =
        [
            "one", "one / two", "one / two / three", "one / two / three / four", "one / two / three / four / five"
        ];
        (await ThreadUnderAsync(other.Client, post)).Should().Equal(whole);

        await AskToBeDeletedAsync(leaving);
        (await ThreadUnderAsync(other.Client, post)).Should().Equal(
            "one", $"one / {Emptied}", $"one / {Emptied} / {Emptied}", $"one / {Emptied} / {Emptied} / four");

        await SignInAgainAsync(leaving);
        (await ThreadUnderAsync(other.Client, post)).Should().Equal(whole, "signing in takes the deletion back");
    }

    /// <summary>What happened somewhere is counted from what members reported and others confirmed.</summary>
    [Fact]
    public async Task What_they_reported_does_not_count_for_the_safety_of_a_place()
    {
        var author = await MemberAsync();
        var place = new TestStreet(-4.6533, 55.4811);
        var area = $"/{Country}/{Words("cove-")}";

        var report = await UpdateAsync(author, "A window was broken last night.", place, "Police");
        await Factory.ReadAsync(async db =>
        {
            var post = await db.Set<CommunityPost>().SingleAsync(row => row.Id == CommunityPostId.From(report));
            var (total, verified) = ConfirmationThresholds.For(UrgencyLevel.Normal);

            for (var index = 0; index < total; index++)
            {
                post.RecordCorroboration(index < verified, 1);
            }

            db.Entry(post).Reference(row => row.Location).TargetEntry!.Property("HierarchyPath").CurrentValue = area;

            return await db.SaveChangesAsync();
        });

        await HiddenWhileWaitingAsync(author, new Dictionary<string, Func<Task<int>>>
        {
            ["in the area"] = () => CountedAsync(reports =>
                reports.CountCorroboratedAsync(area, DateTimeOffset.UtcNow, TimeSpan.FromDays(7))),
            ["around the point"] = () => CountedAsync(reports => reports.CountCorroboratedWithinAsync(
                place.Latitude, place.Longitude, 1, DateTimeOffset.UtcNow, TimeSpan.FromDays(7)))
        });

        Task<int> CountedAsync(Func<ICommunitySafetyReports, Task<CommunitySafetyReportCounts>> count) =>
            AskAsync<ICommunitySafetyReports, int>(async reports => (await count(reports)).ByCategory["Police"]);
    }

    [Fact]
    public async Task Staff_still_open_the_post()
    {
        var author = await MemberAsync();
        var staff = await StaffAsync("Moderator");

        var post = await UpdateAsync(author, "Somebody reported this one.", Street);

        await AskToBeDeletedAsync(author);

        (await Opens(staff.Client, $"{Root}/posts/{post}")()).Should().Be(1);
    }

    /// <summary>
    /// A link that says more than "not found" would tell a stranger that somebody is leaving, and nobody would
    /// answer what is written there.
    /// </summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_something_that_was_never_there()
    {
        var author = await MemberAsync();
        var reader = await MemberAsync();

        var post = await UpdateAsync(author, "The bus is late again.", Street);
        var comment = await SayAsync(author, post, "And the next one too.");

        await AskToBeDeletedAsync(author);

        await AnswersAsForNothingAsync(reader.Client, Root + "/posts/{0}", post);
        await AnswersAsForNothingAsync(reader.Client, Root + "/posts/{0}/revisions", post);

        foreach (var (path, id, body) in ((string, Guid, object)[])
        [
            ("posts/{0}/comments", post, new { body = "Which line?" }),
            ("comments/{0}/replies", comment, new { body = "Which one?" }),
            ("posts/{0}/reactions", post, new { reactionKey = "like" })
        ])
        {
            await RefusesAsForNothingAsync(reader.Client, HttpMethod.Post, $"{Root}/{path}", id, body);
        }
    }

    /// <summary>A vote is answered with the question, so it would show what the post no longer does.</summary>
    [Fact]
    public async Task Nobody_votes_in_their_poll_while_they_wait()
    {
        var author = await MemberAsync();
        var voter = await MemberAsync();

        var asked = await PostAsync(author, $"{Root}/posts", new
        {
            body = "Does the ferry run on Sundays?",
            category = "Transportation",
            poll = new
            {
                question = "Does the ferry run on Sundays?",
                options = new[] { new { label = "Yes" }, new { label = "No" } }
            }
        });
        var post = asked.GetProperty("postId").GetGuid();
        var vote = new
        {
            optionIds = new[] { asked.GetProperty("poll").GetProperty("options")[0].GetProperty("optionId").GetGuid() }
        };

        await AskToBeDeletedAsync(author);
        await RefusesAsForNothingAsync(voter.Client, HttpMethod.Post, Root + "/posts/{0}/poll/votes", post, vote);

        await SignInAgainAsync(author);
        await PostAsync(voter, $"{Root}/posts/{post}/poll/votes", vote);
    }

    private static async Task<Guid> SayAsync(WaitingTestMember member, Guid post, string body) =>
        (await PostAsync(member, $"{Root}/posts/{post}/comments", new { body })).GetProperty("commentId").GetGuid();

    private static async Task AnswerAsync(WaitingTestMember member, Guid comment, string body) =>
        await PostAsync(member, $"{Root}/comments/{comment}/replies", new { body });
}
