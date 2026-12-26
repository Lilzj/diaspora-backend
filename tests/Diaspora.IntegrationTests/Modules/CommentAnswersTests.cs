using System.Net;
using Diaspora.Contracts.Community.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Policies;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.Persistence;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.CommentThreadTestDriver;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A comment can be answered, and so can the answer. The thread holds all of them, each beneath the one it answers
/// (24 Dec 2026). Until then it held the first two levels: what was written further down was kept, counted and
/// announced, and shown to nobody.
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class CommentAnswersTests : PageReadersTestBase
{
    private const string Community = "/api/v1/community";

    public CommentAnswersTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task An_answer_is_in_the_thread_at_every_level()
    {
        var author = await PersonAsync();
        var first = await PersonAsync();
        var second = await PersonAsync();
        var post = await author.PublishPostAsync("Is the market open on Friday?");

        var one = await CommentUnderAsync(first.Client, post, "one");
        var two = await AnswerToAsync(second.Client, one, "two");
        var three = await AnswerToAsync(first.Client, two, "three");
        await AnswerToAsync(second.Client, three, "four");

        Reader[] readers =
        [
            new("who wrote the post", author.Client),
            new("who wrote one and three", first.Client),
            new("who wrote two and four", second.Client),
            .. (await OthersAsync())[..2]
        ];

        foreach (var reader in readers)
        {
            (await ThreadUnderAsync(reader.Client, post)).Should().Equal(
                ["one", "one / two", "one / two / three", "one / two / three / four"], reader.Name);
        }
    }

    /// <summary>A phone has no room for more steps to the right, so from there on the answers are drawn at the sixth.</summary>
    [Fact]
    public async Task Past_the_sixth_level_an_answer_keeps_its_place_and_is_drawn_no_further_in()
    {
        var writer = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        await ChainUnderAsync(writer.Client, post, deepest: 8);

        (await ThreadUnderAsync(writer.Client, post)).Should().HaveCount(9)
            .And.HaveElementAt(8, "0 / 1 / 2 / 3 / 4 / 5 / 6 / 7 / 8");

        var places = PlacesIn(await writer.GetAsync($"{Community}/posts/{post}/comments")).ToList();
        places.Select(place => place.Comment.GetProperty("depth").GetInt32()).Should().Equal(0, 1, 2, 3, 4, 5, 6, 7, 8);
        places.Select(place => place.Comment.GetProperty("renderedDepth").GetInt32())
            .Should().Equal(0, 1, 2, 3, 4, 5, 6, 6, 6);
    }

    [Fact]
    public async Task What_staff_took_down_takes_what_is_beneath_it_along_at_every_level()
    {
        var writer = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        var one = await CommentUnderAsync(writer.Client, post, "one");
        var two = await AnswerToAsync(writer.Client, one, "two");
        var three = await AnswerToAsync(writer.Client, two, "three");
        await AnswerToAsync(writer.Client, three, "four");
        await AnswerToAsync(writer.Client, two, "aside");

        string[] whole =
            ["one", "one / two", "one / two / three", "one / two / three / four", "one / two / aside"];
        (await ThreadUnderAsync(writer.Client, post)).Should().Equal(whole);

        await HideAsync(three);
        (await ThreadUnderAsync(writer.Client, post)).Should().Equal("one", "one / two", "one / two / aside");

        await HideAsync(two);
        (await ThreadUnderAsync(writer.Client, post)).Should().Equal("one");

        await RestoreAsync(two);
        await RestoreAsync(three);
        (await ThreadUnderAsync(writer.Client, post)).Should().Equal(whole, "staff put both back");
    }

    /// <summary>Whoever answered it would otherwise be answering nobody.</summary>
    [Fact]
    public async Task What_its_writer_deleted_keeps_its_place_and_what_is_beneath_it()
    {
        var writer = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        var one = await CommentUnderAsync(writer.Client, post, "one");
        var two = await AnswerToAsync(writer.Client, one, "two");
        var three = await AnswerToAsync(writer.Client, two, "three");
        await AnswerToAsync(writer.Client, three, "four");

        (await writer.Client.DeleteAsync($"{Community}/comments/{three}")).EnsureSuccessStatusCode();

        (await ThreadUnderAsync(writer.Client, post)).Should().Equal(
            "one", "one / two", $"one / two / {Emptied}", $"one / two / {Emptied} / four");
    }

    /// <summary>A page of a thread is a page of top-level comments, each with all that was said beneath it.</summary>
    [Fact]
    public async Task Answers_come_with_the_comment_they_are_beneath_and_with_no_other_page()
    {
        var writer = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");

        foreach (var name in (string[])["older", "newer"])
        {
            var comment = await CommentUnderAsync(writer.Client, post, name);
            var answer = await AnswerToAsync(writer.Client, comment, "two");
            await AnswerToAsync(writer.Client, answer, "three");
        }

        var page = await writer.GetAsync($"{Community}/posts/{post}/comments?limit=1");
        PlacesIn(page).Select(place => place.Words)
            .Should().Equal("newer", "newer / two", "newer / two / three");

        var next = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
        PlacesIn(await writer.GetAsync($"{Community}/posts/{post}/comments?limit=1&cursor={next}"))
            .Select(place => place.Words)
            .Should().Equal("older", "older / two", "older / two / three");
    }

    // ── As deep as it goes, and as long ──────────────────────────────────────────────────────

    /// <summary>
    /// A thread is sent as one document, with every answer inside the one above it, and there is an end to how deep such
    /// a document goes. An answer past it would close the thread for everybody. One that somebody likes takes most room.
    /// </summary>
    [Fact]
    public async Task The_deepest_answer_there_can_be_is_in_the_thread_and_the_next_is_refused()
    {
        var writer = await PersonAsync();
        var reader = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        var chain = await ChainUnderAsync(writer.Client, post, CommunityLimits.MaxCommentDepth);
        await DataAsync(await reader.PostAsync(
            $"{Community}/content/comment/{chain[^1]}/reactions", new { reactionKey = "like" }));

        var refusal = await Refusal.ReadAsync(
            await reader.PostAsync($"{Community}/comments/{chain[^1]}/replies", new { body = "One more." }));
        refusal.Status.Should().Be(HttpStatusCode.BadRequest);
        refusal.Code.Should().Be(CommunityErrorCodes.CommentDepthExceeded);

        (await ThreadUnderAsync(reader.Client, post)).Should().HaveCount(chain.Count);
        PlacesIn(await reader.GetAsync($"{Community}/posts/{post}/comments")).Last().Comment
            .GetProperty("reactions").GetProperty("reactions").GetArrayLength().Should().Be(1, "somebody likes it");
    }

    /// <summary>No route writes such a row. One that is there all the same closes the thread for nobody.</summary>
    [Fact]
    public async Task An_answer_that_lies_deeper_than_that_is_left_out_and_counted()
    {
        var writer = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        var chain = await ChainUnderAsync(writer.Client, post, CommunityLimits.MaxCommentDepth);
        var deepest = CommentId.From(chain[^1]);
        var deeper = CommentId.From(await AnswerToAsync(writer.Client, chain[^2], "deeper"));

        await Factory.ChangeAsync(async db =>
        {
            var above = await db.Set<Comment>().SingleAsync(row => row.Id == deepest);
            above.AdjustReplies(1);

            await db.Set<Comment>().Where(row => row.Id == deeper).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.ParentCommentId, deepest)
                .SetProperty(row => row.Depth, above.Depth + 1)
                .SetProperty(row => row.Path, $"{above.Path}/{deeper.Value:N}"));
        });

        var thread = await writer.GetAsync($"{Community}/posts/{post}/comments");
        PlacesIn(thread).Select(place => place.Id).Should().Equal(chain);
        PlacesIn(thread).Last().Comment.GetProperty("replyCount").GetInt32().Should().Be(1);
        thread.GetProperty("totalCount").GetInt32().Should().Be(chain.Count + 1);
    }

    [Fact]
    public async Task A_very_long_conversation_comes_without_its_far_end_and_says_that_there_is_more()
    {
        const int Nearest = CommunityLimits.MaxRepliesPerRootComment - 50;
        const int Further = 80;

        var writer = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        var brief = await CommentUnderAsync(writer.Client, post, "brief");
        await AnswerToAsync(writer.Client, await AnswerToAsync(writer.Client, brief, "two"), "three");
        var endless = CommentId.From(await CommentUnderAsync(writer.Client, post, "endless"));

        await Factory.ChangeAsync(async db =>
        {
            var answers = AnswersTo(db, await db.Set<Comment>().SingleAsync(row => row.Id == endless), Nearest);
            answers.Take(Further).ToList().ForEach(answer => AnswersTo(db, answer, 1));
        });

        var thread = await writer.GetAsync($"{Community}/posts/{post}/comments");
        var places = PlacesIn(thread).ToList();

        places.Where(place => place.Words.StartsWith("brief", StringComparison.Ordinal))
            .Select(place => place.Words)
            .Should().Equal(["brief", "brief / two", "brief / two / three"], "the other conversation is all there");
        places.Where(place => place.Words.StartsWith("endless", StringComparison.Ordinal))
            .GroupBy(place => place.Comment.GetProperty("depth").GetInt32(), (_, level) => level.Count())
            .Should().Equal([1, Nearest, 50], "the nearest come first");
        places.Should().OnlyContain(place => AnsweredBy(place) == place.Above, "each is beneath what it answers");

        places.Sum(place => place.Comment.GetProperty("replyCount").GetInt32()
                - place.Comment.GetProperty("replies").GetArrayLength())
            .Should().Be(Further - 50, "the comments say how many more there are");
        thread.GetProperty("totalCount").GetInt32().Should().Be(places.Count + Further - 50);
    }

    /// <summary>
    /// A comment whose parent is not there is drawn at the top, as if it answered nobody. So wherever a limit falls, what
    /// it leaves out is left out with everything beneath it.
    /// </summary>
    [Fact]
    public async Task Wherever_the_limit_falls_no_answer_comes_without_the_one_it_answers()
    {
        var writer = await PersonAsync();
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        var one = CommentId.From(await CommentUnderAsync(writer.Client, post, "one"));
        var other = CommentId.From(await CommentUnderAsync(writer.Client, post, "other"));
        List<Comment> beneath = [];

        await Factory.ChangeAsync(async db =>
        {
            var near = AnswersTo(db, await db.Set<Comment>().SingleAsync(row => row.Id == one), 4);
            var further = near.SelectMany(answer => AnswersTo(db, answer, 2)).ToList();
            var furthest = AnswersTo(db, further[^1], 2);
            var last = AnswersTo(db, furthest[^1], 1);
            beneath = [.. near, .. further, .. furthest, .. last];

            // A pin puts an answer before its neighbours, and never before what it is beneath.
            near[^1].Pin(true);
            last[0].Pin(true);

            AnswersTo(db, AnswersTo(db, await db.Set<Comment>().SingleAsync(row => row.Id == other), 1)[0], 1);
        });

        var (newest, pinned) = (beneath[0].Id, beneath[3].Id);
        await Factory.ChangeAsync(db => db.Set<Comment>().Where(row => row.Id == newest).ExecuteUpdateAsync(
            set => set.SetProperty(row => row.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(1))));

        using var scope = Factory.Services.CreateScope();
        var comments = scope.ServiceProvider.GetRequiredService<ICommentRepository>();
        var content = ContentReference.Create(CommunityContentType.Post, post);

        for (var most = 1; most <= beneath.Count + 1; most++)
        {
            var shown = await comments.ListRepliesAsync(content, [one, other], most, includeHidden: false);
            var there = shown.Select(answer => answer.Id).Append(one).Append(other).ToHashSet();
            var ofOne = shown.Where(answer => beneath.Exists(row => row.Id == answer.Id)).ToList();

            using var _ = new AssertionScope($"a limit of {most}");
            shown.Should().OnlyContain(answer => there.Contains(answer.ParentCommentId!));
            ofOne.Select(answer => answer.Depth).Order().Should().Equal(
                beneath.Select(answer => answer.Depth).Order().Take(most), "the nearest come first");
            ofOne.Should().Contain(answer => answer.Id == pinned, "and what is pinned before its neighbours");
            ofOne.Exists(answer => answer.Id == newest).Should().Be(most >= 4, "the newest of the nearest is their last");
            (shown.Count - ofOne.Count).Should().Be(Math.Min(most, 2), "each conversation has the limit to itself");
        }
    }

    /// <summary>Answers written straight into the table, for a conversation that nobody types over HTTP.</summary>
    private static List<Comment> AnswersTo(DiasporaDbContext db, Comment above, int times)
    {
        var answers = Enumerable.Range(1, times).Select(number => Comment.Create(
            ContentReference.Create(above.Content.Type, above.Content.Id),
            above.AuthorId,
            CommentBody.Create($"{number}").Value,
            above,
            DateTimeOffset.UtcNow).Value).ToList();

        db.AddRange(answers);
        above.AdjustReplies(times);

        return answers;
    }

    private Task HideAsync(Guid comment) => ChangeAsync<Comment>(
        row => row.Id == CommentId.From(comment), row => row.HidePendingReview().IsSuccess.Should().BeTrue());

    private Task RestoreAsync(Guid comment) => ChangeAsync<Comment>(
        row => row.Id == CommentId.From(comment), row => row.RestoreFromModeration().IsSuccess.Should().BeTrue());
}
