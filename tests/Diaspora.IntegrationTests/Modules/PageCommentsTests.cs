using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Application.Services;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Domain.ValueObjects;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.HiddenWhileWaitingTestBase;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The comments under a page are part of it (24 Dec 2026): whoever may open the page reads them and may add one, and to
/// everybody else the thread answers as it does under something that was never there.
/// <para>
/// Community keeps the comments, and the module that keeps a page knows who may open it. So nothing here says who that
/// should be without asking the page too: the two have to give the same answer.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class PageCommentsTests : PublishedPagesTestBase
{
    private const string Content = $"{Community}/content";
    private const string Replies = $"{Community}/comments/{{0}}/replies";

    private static readonly string[] Discussable =
        ["post", "event", "guide", "notice", "housing", "marketplace", "provider"];

    private static readonly object Remark = new { body = "Is it still on?" };

    public PageCommentsTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>Every kind of page that takes comments, by its name in the address of a thread.</summary>
    public static TheoryData<string> Kinds => new([.. Discussable]);

    // ── Every kind of page ───────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task The_comments_open_and_close_with_the_page(string kind)
    {
        var owner = await OwnerAsync(kind);
        var page = await DiscussedAsync(kind, await PublishAsync(owner, kind));
        Reader[] readers = [new("whoever put it up", owner.Client), .. await SignedInAsync()];

        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "it is public");
        await EachAddsOneAsync(page, readers);

        await TakeDownAsync(owner, kind, page.Id);
        (await OpensForAsync(page, readers)).Should().Equal(["whoever put it up", Staff], "staff took it down");

        await PutBackAsync(owner, kind, page.Id);
        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "staff put it back");
        await EachAddsOneAsync(page, readers);
    }

    /// <summary>Nothing says that somebody is at work on something.</summary>
    [Theory]
    [InlineData("post")]
    [InlineData("event")]
    [InlineData("guide")]
    [InlineData("notice")]
    [InlineData("housing")]
    [InlineData("marketplace")]
    public async Task A_draft_answers_like_something_that_is_not_there(string kind)
    {
        var owner = await OwnerAsync(kind);
        var draft = await DraftAsync(owner, kind);
        Reader[] readers = [new("whoever is writing it", owner.Client), .. await SignedInAsync()];

        (await GotByAsync(readers, Pages[kind] + draft)).Should().Equal("whoever is writing it", Staff);
        await IsNotThereForAsync(readers[1], kind, draft);
    }

    /// <summary>The next kind of page that takes comments is asked about here too.</summary>
    [Fact]
    public void Every_kind_of_page_that_takes_comments_is_asked_about_above()
    {
        using var scope = Factory.Services.CreateScope();
        var references = scope.ServiceProvider.GetRequiredService<ContentReferenceResolver>();

        references.SupportedTypes.Where(references.TakesComments).Should().BeEquivalentTo(
            Discussable.Select(kind => references.Resolve(kind, Guid.NewGuid()).Value.Type));
    }

    /// <summary>Their threads say so without looking for the one that is named.</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("job")]
    [InlineData("member")]
    [InlineData("comment")]
    public async Task What_takes_no_comments_says_so_whether_or_not_it_is_there(string kind)
    {
        var owner = await PersonAsync();
        var reader = await PersonAsync();
        var thread = ThreadOf(kind);
        var thing = kind switch
        {
            "organization" => await owner.PublishOrganisationAsync("Ama Mensah"),
            "job" => await owner.PublishJobAsync("Night nurse"),
            "member" => owner.Id,
            _ => await owner.PublishCommentAsync(reader, "Until six.")
        };

        var closed = await AnswerAsync(reader.Client, HttpMethod.Get, thread, thing);
        closed.Should().Contain("\"commentsClosed\":true");
        closed.Should().Be(await AnswerAsync(reader.Client, HttpMethod.Get, thread, Guid.NewGuid()));

        var refused = await AnswerAsync(reader.Client, HttpMethod.Post, thread, thing, Remark);
        refused.Should().StartWith("409 ").And.Contain("community.comment.closed");
        refused.Should().Be(await AnswerAsync(reader.Client, HttpMethod.Post, thread, Guid.NewGuid(), Remark));
    }

    // ── Pages that are for some ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_comments_on_a_post_are_for_whoever_the_post_is_for()
    {
        var author = await PersonAsync();
        var follower = await PersonAsync();
        Reader[] readers =
            [new("the author", author.Client), new("a follower", follower.Client), .. await SignedInAsync()];

        async Task<Discussed> OwnAsync(string visibility, bool publish = true) =>
            await DiscussedAsync("post", (await author.PostWithPhotoAsync(visibility, publish)).Id, author);

        await DataAsync(await follower.PostAsync(
            $"/api/v1/community/follows/{author.Id}", new { targetType = "member" }));

        (await OpensForAsync(await OwnAsync("Public", publish: false), readers))
            .Should().Equal(["the author", Staff], "it is a draft");
        (await OpensForAsync(await OwnAsync("Private"), readers)).Should().Equal("the author");

        var forFollowers = await OwnAsync("Followers");
        (await OpensForAsync(forFollowers, readers)).Should().Equal("the author", "a follower");
        await EachAddsOneAsync(forFollowers, readers[..2]);

        var post = await OwnAsync("Public");
        (await OpensForAsync(post, readers)).Should().Equal(NamesOf(readers));

        await DataAsync(await author.Client.DeleteAsync(Pages["post"] + post.Id));
        (await OpensForAsync(post, readers[1..])).Should().BeEmpty("it was deleted");
    }

    [Fact]
    public async Task The_comments_under_an_event_are_for_whoever_the_event_is_for()
    {
        var organizer = await PersonAsync();
        var member = await PersonAsync();
        var organization = await organizer.OrganizationAsync();
        var membership = await member.JoinAsync(organization);
        var gathering = await organizer.EventAsync(organization.Id);
        var page = await DiscussedAsync("event", gathering.Id);
        Reader[] readers =
            [new("the organizer", organizer.Client), new("a member", member.Client), .. await SignedInAsync()];

        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "it is public");

        await organizer.ShowToAsync(gathering, "MembersOnly");
        (await OpensForAsync(page, readers)).Should().Equal("the organizer", "a member", Staff);
        await EachAddsOneAsync(page, readers[..2]);

        await DataAsync(await organizer.Client.DeleteAsync($"{organization.Path}/members/{membership}"));
        (await OpensForAsync(page, readers)).Should().Equal(["the organizer", Staff], "nobody else belongs to it now");

        await organizer.ShowToAsync(gathering, "Unlisted");
        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "whoever has the link may open it");

        await organizer.ShowToAsync(gathering, "Private");
        (await OpensForAsync(page, readers)).Should().Equal("the organizer", Staff);

        await organizer.ShowToAsync(gathering, "Public");
        await organizer.DoAsync(gathering, "archive");
        (await OpensForAsync(page, readers)).Should().Equal(["the organizer", Staff], "it was put away");

        await DataAsync(await organizer.Client.DeleteAsync(gathering.Path));
        (await OpensForAsync(page, readers[1..])).Should().BeEmpty("it was deleted");
    }

    [Fact]
    public async Task The_comments_under_a_guide_are_for_whoever_the_guide_is_for()
    {
        var author = await PersonAsync();
        var guide = await author.GuideAsync();
        var page = await DiscussedAsync("guide", guide.Id);
        Reader[] readers = [new("the author", author.Client), .. await SignedInAsync()];

        await author.WriteGuideAsync(guide.Id, visibility: "Private");
        (await OpensForAsync(page, readers)).Should().Equal("the author", Staff);

        await author.WriteGuideAsync(guide.Id, visibility: "Unlisted");
        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "whoever has the link may open it");
        await EachAddsOneAsync(page, readers);

        await author.DoAsync(guide, "archive");
        (await OpensForAsync(page, readers)).Should().Equal(["the author", Staff], "it was put away");
    }

    /// <summary>No route sets this for a business yet. Its page asks for it all the same.</summary>
    [Fact]
    public async Task The_comments_under_a_business_are_for_whoever_the_business_is_for()
    {
        var owner = await PersonAsync();
        var page = await DiscussedAsync("provider", await PublishAsync(owner, "provider"));
        Reader[] readers = [new("the owner", owner.Client), .. await SignedInAsync()];

        Task ShowItToAsync(ProviderVisibility audience) => ChangeAsync<Provider>(
            row => row.Id == ProviderId.From(page.Id), row => row.SetVisibility(audience).IsSuccess.Should().BeTrue());

        await ShowItToAsync(ProviderVisibility.Private);
        (await OpensForAsync(page, readers)).Should().Equal("the owner", Staff);

        await ShowItToAsync(ProviderVisibility.Unlisted);
        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "whoever has the link may open it");
    }

    /// <summary>What they agreed is theirs too: its page still opens for them, and what was said there with it.</summary>
    [Theory]
    [InlineData("housing")]
    [InlineData("marketplace")]
    public async Task What_was_put_away_keeps_its_comments_for_whoever_dealt_with_it(string kind)
    {
        var owner = await PersonAsync();
        var dealt = await PersonAsync();
        var page = await DiscussedAsync(kind, await PublishAsync(owner, kind));
        Reader[] readers =
            [new("whoever put it up", owner.Client), new("whoever dealt with them", dealt.Client), .. await SignedInAsync()];

        _ = kind == "housing" ? await dealt.AskToViewAsync(page.Id) : await dealt.MakeOfferAsync(page.Id);
        await owner.SendAsync($"{Pages[kind]}{page.Id}/archive", new { });

        (await OpensForAsync(page, readers)).Should().Equal("whoever put it up", "whoever dealt with them", Staff);
    }

    // ── What staff took down ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task What_staff_took_down_is_neither_shown_nor_counted()
    {
        var reader = await PersonAsync();
        var page = await DiscussedAsync("post", await (await PersonAsync()).PublishPostAsync("Is the market open on Friday?"));
        var kept = await ReplyAsync(await PersonAsync(), page.Comment);
        var taken = await ReplyAsync(await PersonAsync(), page.Comment);

        await ShowsAsync(reader, page, page.Comment, kept, taken);

        await HideCommentAsync(taken);
        await ShowsAsync(reader, page, page.Comment, kept);

        await RestoreCommentAsync(taken);
        await ShowsAsync(reader, page, page.Comment, kept, taken);

        await HideCommentAsync(page.Comment);
        await ShowsAsync(reader, page);

        await RestoreCommentAsync(page.Comment);
        await ShowsAsync(reader, page, page.Comment, kept, taken);
    }

    /// <summary>Nobody would read an answer there, and whoever wrote it would wait for one.</summary>
    [Fact]
    public async Task What_is_beneath_something_that_staff_took_down_goes_with_it()
    {
        var reader = await PersonAsync();
        var writer = await PersonAsync();
        var picture = await writer.PictureAsync();
        var page = await DiscussedAsync("post", await (await PersonAsync()).PublishPostAsync("Is the market open on Friday?"));
        var taken = await ReplyAsync(await PersonAsync(), page.Comment);
        var beneath = await ReplyAsync(writer, taken, picture);
        var others = await SignedInAsync();

        (await GotByAsync(others, $"{Media}/{picture}/content")).Should().Equal(NamesOf(others));

        await HideCommentAsync(taken);

        await ShowsAsync(reader, page, page.Comment);
        await RefusesAsForNothingAsync(reader.Client, HttpMethod.Post, Replies, taken, Remark);
        await RefusesAsForNothingAsync(reader.Client, HttpMethod.Post, Replies, beneath, Remark);
        (await GotByAsync(others, $"{Media}/{picture}/content")).Should().BeEmpty("the thread leaves it out");

        await RestoreCommentAsync(taken);

        await ReplyAsync(reader, taken);
        await ReplyAsync(reader, beneath);
        (await GotByAsync(others, $"{Media}/{picture}/content")).Should().Equal(NamesOf(others));
    }

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Something that takes comments, and one that is under it, with a picture.</summary>
    private sealed record Discussed(string Kind, Guid Id, Guid Comment, Guid Picture);

    /// <summary>
    /// The names of those a page opens for. They get what is said under it and the pictures in that. To anybody else
    /// but staff the thread says what it says under something that was never there, and nobody else adds to it.
    /// </summary>
    private static async Task<List<string>> OpensForAsync(Discussed page, params Reader[] readers)
    {
        var opensFor = await GotByAsync(readers, Pages[page.Kind] + page.Id);

        using var _ = new AssertionScope();

        (await ReadByAsync(readers, page)).Should().Equal(
            NamesOf(readers.Where(reader => opensFor.Contains(reader.Name) || reader.Name == Staff)),
            "whoever gets the page reads its comments, and otherwise only those who decide about them");
        (await GotByAsync(readers, $"{Media}/{page.Picture}/content")).Should().Equal(
            opensFor, "whoever gets the page sees the pictures in its comments, and nobody else");

        foreach (var reader in readers.Where(reader => !opensFor.Contains(reader.Name)))
        {
            await RefusesAsForNothingAsync(reader.Client, HttpMethod.Post, Replies, page.Comment, Remark);
            await IsNotThereForAsync(reader, page.Kind, page.Id);
        }

        return opensFor;
    }

    /// <summary>The names of those who find the comment in its thread.</summary>
    private static async Task<List<string>> ReadByAsync(Reader[] readers, Discussed page)
    {
        var readBy = new List<string>();

        foreach (var reader in readers)
        {
            if (Shown(await DataAsync(await reader.Client.GetAsync(ThreadOf(page.Kind, page.Id)))).Contains(page.Comment))
            {
                readBy.Add(reader.Name);
            }
        }

        return readBy;
    }

    private static async Task IsNotThereForAsync(Reader reader, string kind, Guid id)
    {
        await RefusesAsForNothingAsync(reader.Client, HttpMethod.Post, ThreadOf(kind), id, Remark);

        if (reader.Name != Staff)
        {
            await AnswersAsForNothingAsync(reader.Client, ThreadOf(kind), id);
        }
    }

    /// <summary>One under the page, and an answer to the one that was there.</summary>
    private static async Task EachAddsOneAsync(Discussed page, params Reader[] readers)
    {
        foreach (var reader in readers)
        {
            await DataAsync(await reader.Client.PostAsJsonAsync(ThreadOf(page.Kind, page.Id), Remark, JsonOptions));
            await DataAsync(await reader.Client.PostAsJsonAsync(AddressOf(Replies, page.Comment), Remark, JsonOptions));
        }
    }

    /// <summary>The thread shows these, in this order, and every number on the page says how many they are.</summary>
    private static async Task ShowsAsync(ListingPerson reader, Discussed page, params Guid[] comments)
    {
        var thread = await reader.GetAsync(ThreadOf(page.Kind, page.Id));
        var post = await reader.GetAsync(Pages[page.Kind] + page.Id);
        var engagement = await reader.GetAsync($"{Content}/{page.Kind}/{page.Id}/engagement");

        using var _ = new AssertionScope();

        Shown(thread).Should().Equal(comments);
        thread.GetProperty("totalCount").GetInt32().Should().Be(comments.Length, "the thread says how long it is");
        post.GetProperty("commentCount").GetInt32().Should().Be(comments.Length, "so does the post");
        engagement.GetProperty("commentCount").GetInt32().Should().Be(comments.Length, "and so do the numbers under it");

        foreach (var comment in thread.GetProperty("comments").EnumerateArray())
        {
            comment.GetProperty("replyCount").GetInt32()
                .Should().Be(comment.GetProperty("replies").GetArrayLength(), "a comment says how many answers it has");
        }
    }

    /// <summary>Every comment in a thread, each before its answers.</summary>
    private static List<Guid> Shown(JsonElement thread) =>
    [
        .. thread.GetProperty("comments").EnumerateArray()
            .SelectMany(comment => comment.GetProperty("replies").EnumerateArray().Prepend(comment))
            .Select(comment => comment.GetProperty("commentId").GetGuid())
    ];

    private static string ThreadOf(string kind) => $"{Content}/{kind}/{{0}}/comments";

    private static string ThreadOf(string kind, Guid id) => AddressOf(ThreadOf(kind), id);

    // ── What people say under it ─────────────────────────────────────────────────────────────

    /// <summary>Somebody comments on it, with a picture. Media gives everybody their own, so a test asks others for it.</summary>
    private async Task<Discussed> DiscussedAsync(string kind, Guid id, ListingPerson? by = null)
    {
        var writer = by ?? await PersonAsync();
        var picture = await writer.PictureAsync();
        var comment = await writer.MakeAsync(
            ThreadOf(kind, id), new { body = "I was there last year.", attachmentMediaId = picture }, "commentId");

        return new Discussed(kind, id, comment, picture);
    }

    private static Task<Guid> ReplyAsync(ListingPerson writer, Guid comment, Guid? picture = null) =>
        writer.MakeAsync(
            AddressOf(Replies, comment), new { body = "So was I.", attachmentMediaId = picture }, "commentId");
}
