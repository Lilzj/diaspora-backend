using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using FluentAssertions.Execution;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Comments under a post and the answers beneath them, written over HTTP, and the thread as a reader gets it
/// (24 Dec 2026).
/// </summary>
public static class CommentThreadTestDriver
{
    /// <summary>What a place in a thread says once the words that were in it are gone.</summary>
    public const string Emptied = "(emptied)";

    private const string Community = "/api/v1/community";

    /// <summary>One comment in a thread: its words behind those of everything it is beneath.</summary>
    public sealed record PlaceInThread(string Words, JsonElement Comment, Guid? Above)
    {
        public Guid Id => Comment.GetProperty("commentId").GetGuid();
    }

    public static Task<Guid> CommentUnderAsync(HttpClient writer, Guid post, string words) =>
        SayAsync(writer, $"{Community}/posts/{post}/comments", words);

    public static Task<Guid> AnswerToAsync(HttpClient writer, Guid comment, string words) =>
        SayAsync(writer, $"{Community}/comments/{comment}/replies", words);

    /// <summary>A comment, an answer to it, an answer to that one, and so on. Each says how deep it is.</summary>
    public static async Task<List<Guid>> ChainUnderAsync(HttpClient writer, Guid post, int deepest)
    {
        var chain = new List<Guid> { await CommentUnderAsync(writer, post, "0") };

        for (var depth = 1; depth <= deepest; depth++)
        {
            chain.Add(await AnswerToAsync(writer, chain[^1], $"{depth}"));
        }

        return chain;
    }

    /// <summary>
    /// The whole thread under a post, each comment before the answers to it: "one", "one / two", "one / two / three".
    /// Every comment names the one it is drawn beneath, and every number on the page says how many there are.
    /// </summary>
    public static async Task<List<string>> ThreadUnderAsync(HttpClient reader, Guid post)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var thread = await DataAsync(await reader.GetAsync($"{Community}/posts/{post}/comments"));
        var card = await DataAsync(await reader.GetAsync($"{Community}/posts/{post}"));
        var places = PlacesIn(thread).ToList();

        using var _ = new AssertionScope();

        thread.GetProperty("totalCount").GetInt32().Should().Be(places.Count, "the thread says how long it is");
        card.GetProperty("commentCount").GetInt32().Should().Be(places.Count, "so does the post");

        foreach (var place in places)
        {
            AnsweredBy(place).Should().Be(place.Above, "it names what it is beneath: {0}", place.Words);
            place.Comment.GetProperty("replyCount").GetInt32().Should().Be(
                place.Comment.GetProperty("replies").EnumerateArray().Count(answer => !IsEmptied(answer)),
                "it says how many answers it has: {0}",
                place.Words);
        }

        return [.. places.Select(place => place.Words)];
    }

    /// <summary>Every comment on a page of a thread, each before the answers to it.</summary>
    public static IEnumerable<PlaceInThread> PlacesIn(JsonElement thread) => Beneath(null, thread.GetProperty("comments"));

    /// <summary>The comment that it says it answers. Nothing for one at the top.</summary>
    public static Guid? AnsweredBy(PlaceInThread place)
    {
        ArgumentNullException.ThrowIfNull(place);

        return place.Comment.TryGetProperty("parentCommentId", out var parent) && parent.ValueKind == JsonValueKind.String
            ? parent.GetGuid()
            : null;
    }

    private static IEnumerable<PlaceInThread> Beneath(PlaceInThread? above, JsonElement comments)
    {
        foreach (var comment in comments.EnumerateArray())
        {
            var words = IsEmptied(comment) ? Emptied : comment.GetProperty("body").GetString()!;
            var place = new PlaceInThread(above is null ? words : $"{above.Words} / {words}", comment, above?.Id);

            yield return place;

            foreach (var answer in Beneath(place, comment.GetProperty("replies")))
            {
                yield return answer;
            }
        }
    }

    private static bool IsEmptied(JsonElement comment) => comment.GetProperty("isTombstoned").GetBoolean();

    private static async Task<Guid> SayAsync(HttpClient writer, string path, string words)
    {
        ArgumentNullException.ThrowIfNull(writer);

        return (await DataAsync(await writer.PostAsJsonAsync(path, new { body = words }, JsonOptions)))
            .GetProperty("commentId").GetGuid();
    }
}
