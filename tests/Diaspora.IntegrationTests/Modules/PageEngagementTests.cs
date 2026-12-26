using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Application.Services;
using Diaspora.Modules.Notifications.Catalog.Rules;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.HiddenWhileWaitingTestBase;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What people do about a page, and the numbers under it, are part of it (24 Dec 2026): whoever may open the page may
/// react to it, save it and share it, and reads how many did. To everybody else each of these answers as it does for
/// something that was never there.
/// <para>
/// Community keeps them, and the module that keeps a page knows who may open it. So nothing here says who that should be
/// without asking the page too: the two have to give the same answer.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class PageEngagementTests : PublishedPagesTestBase
{
    private const string Bookmarks = $"{Community}/bookmarks";
    private const string Conversations = "/api/v1/conversations";
    private const string Polls = "/api/v1/communities/polls";
    private const string Profiles = "/api/v1/trust/profiles/";

    private static readonly object Like = new { reactionKey = "like" };
    private static readonly object Share = new { kind = "external", destination = "whatsapp" };

    public PageEngagementTests(CustomWebApplicationFactory factory) : base(factory) { }

    public static TheoryData<string> Kinds => new([.. Pages.Keys]);

    /// <summary>A business is active as soon as it is made.</summary>
    public static TheoryData<string> KindsWithDrafts => new([.. Pages.Keys.Where(kind => kind != "provider")]);

    // ── Every kind of page ───────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task People_react_to_a_page_and_save_and_share_it_as_long_as_it_opens_for_them(string kind)
    {
        var owner = await OwnerAsync(kind);
        var page = await CountedAsync(owner, kind, await PublishAsync(owner, kind));
        Reader[] readers = [new("whoever put it up", owner.Client), .. await SignedInAsync()];

        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "it is public");

        // A notice is taken down by putting it away, and one that is put away is only read.
        await TakeDownAsync(owner, kind, page.Id);
        (await OpensForAsync(page, readers, onlyToRead: kind == "notice"))
            .Should().Equal(["whoever put it up", Staff], "staff took it down");

        await PutBackAsync(owner, kind, page.Id);
        (await OpensForAsync(page, readers)).Should().Equal(NamesOf(readers), "staff put it back");
    }

    /// <summary>Nothing says that somebody is at work on something.</summary>
    [Theory]
    [MemberData(nameof(KindsWithDrafts))]
    public async Task A_draft_answers_like_something_that_is_not_there(string kind)
    {
        var owner = await OwnerAsync(kind);
        var draft = await CountedAsync(owner, kind, await DraftAsync(owner, kind));
        Reader[] readers = [new("whoever is writing it", owner.Client), .. await SignedInAsync()];

        (await OpensForAsync(draft, readers)).Should().Equal("whoever is writing it", Staff);
    }

    /// <summary>The next kind of thing that Community keeps this for is asked about here too.</summary>
    [Fact]
    public void Every_kind_of_thing_is_asked_about_here()
    {
        using var scope = Factory.Services.CreateScope();
        var references = scope.ServiceProvider.GetRequiredService<ContentReferenceResolver>();

        references.SupportedTypes.Should().BeEquivalentTo(
            ((string[])[.. Pages.Keys, "comment", "member", "message", "poll"])
                .Select(kind => references.Resolve(kind, Guid.NewGuid()).Value.Type));
    }

    // ── What has no page of its own ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("post")]
    [InlineData("event")]
    public async Task A_comment_opens_and_closes_with_the_page_it_is_under(string kind)
    {
        var owner = await OwnerAsync(kind);
        var writer = await PersonAsync();
        var page = await PublishAsync(owner, kind);
        var comment = await CountedAsync(
            writer, "comment", await SayAsync(writer, $"{Community}/content/{kind}/{page}/comments"), Pages[kind] + page);
        Reader[] readers =
            [new("whoever put it up", owner.Client), new("whoever said it", writer.Client), .. await SignedInAsync()];

        (await OpensForAsync(comment, readers)).Should().Equal(NamesOf(readers), "the page is public");

        await TakeDownAsync(owner, kind, page);
        (await OpensForAsync(comment, readers)).Should().Equal(["whoever put it up", Staff], "staff took the page down");

        await PutBackAsync(owner, kind, page);
        (await OpensForAsync(comment, readers)).Should().Equal(NamesOf(readers), "staff put the page back");
    }

    /// <summary>The thread shows neither it nor what is beneath it, whoever asks.</summary>
    [Fact]
    public async Task A_comment_that_staff_took_down_is_not_there_and_nor_is_what_was_said_beneath_it()
    {
        var writer = await PersonAsync();
        var post = Pages["post"] + await (await PersonAsync()).PublishPostAsync("Is the market open on Friday?");
        var taken = await CountedAsync(writer, "comment", await SayAsync(writer, $"{post}/comments"), post);
        var beneath = await CountedAsync(
            writer, "comment", await SayAsync(writer, $"{Community}/comments/{taken.Id}/replies"), post);
        Reader[] readers = [new("whoever said it", writer.Client), .. await SignedInAsync()];

        await HideCommentAsync(taken.Id);

        foreach (var reader in readers)
        {
            await IsNotThereForAsync(reader, taken);
            await IsNotThereForAsync(reader, beneath);
        }

        await RestoreCommentAsync(taken.Id);
        (await OpensForAsync(taken, readers)).Should().Equal(NamesOf(readers));
        (await OpensForAsync(beneath, readers)).Should().Equal(NamesOf(readers));
    }

    /// <summary>Out of sight from the day they ask, and staff still open the page of somebody who did.</summary>
    [Fact]
    public async Task Somebody_is_there_until_they_ask_for_their_account_to_be_deleted()
    {
        var (phone, account) = await RegisterVerifiedMemberAsync();
        var member = Factory.Person(account);
        var readers = await SignedInAsync();

        // A profile page is made for whoever does something that counts for their standing.
        await member.SendAsync(
            "/api/v1/location/me/countries",
            new { countryCode = "SC", arrivedOn = new DateOnly(2014, 3, 1), role = "Worker" });
        await Factory.DrainOutboxAsync();

        var profile = await CountedAsync(member, "member", member.Id, Profiles + member.Id);

        (await OpensForAsync(profile, readers)).Should().Equal(NamesOf(readers));

        await member.SendAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" });
        (await OpensForAsync(profile, readers)).Should().Equal(Staff);

        (await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }))
            .IsSuccessStatusCode.Should().BeTrue("signing in is all it takes to keep an account");
        (await OpensForAsync(profile, readers)).Should().Equal(NamesOf(readers));
    }

    [Fact]
    public async Task A_message_is_for_the_people_in_its_conversation()
    {
        var sender = await PersonAsync();
        var recipient = await PersonAsync();
        var conversation = await sender.MakeAsync(
            Conversations,
            new
            {
                recipientId = recipient.Id,
                context = new { type = "MarketplaceListing", entityId = $"{Guid.NewGuid()}", entityTitle = "A lamp" }
            },
            "conversationId");
        var message = await CountedAsync(
            sender,
            "message",
            await sender.MakeAsync(
                $"{Conversations}/{conversation}/messages", new { text = "Is it still for sale?" }, "messageId"),
            $"{Conversations}/{conversation}");

        (await OpensForAsync(
                message,
                [new("whoever sent it", sender.Client), new("whoever got it", recipient.Client), .. await SignedInAsync()]))
            .Should().Equal("whoever sent it", "whoever got it");
    }

    // ── Pages that are for some ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_post_is_for_whoever_it_was_written_for()
    {
        var author = await PersonAsync();
        var follower = await PersonAsync();
        Reader[] readers =
            [new("the author", author.Client), new("a follower", follower.Client), .. await SignedInAsync()];

        async Task<Thing> OwnAsync(string visibility) =>
            await CountedAsync(author, "post", (await author.PostWithPhotoAsync(visibility)).Id);

        await FollowAsync(follower, author);

        (await OpensForAsync(await OwnAsync("Private"), readers)).Should().Equal("the author");
        (await OpensForAsync(await OwnAsync("Followers"), readers)).Should().Equal("the author", "a follower");

        var post = await OwnAsync("Public");
        (await OpensForAsync(post, readers)).Should().Equal(NamesOf(readers));

        await DataAsync(await author.Client.DeleteAsync(post.Page));
        (await OpensForAsync(post, readers[1..])).Should().BeEmpty("it was deleted");
    }

    /// <summary>Posts have two routes of their own for the same thing.</summary>
    [Fact]
    public async Task The_routes_of_a_post_ask_the_same()
    {
        var author = await PersonAsync();
        var follower = await PersonAsync();
        var stranger = await PersonAsync();
        var post = (await author.PostWithPhotoAsync("Followers")).Id;

        await FollowAsync(follower, author);

        foreach (var (what, body) in ((string, object)[])[("reactions", Like), ("shares", Share)])
        {
            await RefusesAsForNothingAsync(
                stranger.Client, HttpMethod.Post, $"{Pages["post"]}{{0}}/{what}", post, body);
            await follower.SendAsync($"{Pages["post"]}{post}/{what}", body);
        }
    }

    /// <summary>A poll that is not for somebody says so on its page. Nothing else says that it is there.</summary>
    [Fact]
    public async Task A_poll_is_for_whoever_was_asked()
    {
        var organizer = await PersonAsync();
        var member = await PersonAsync();
        var invited = await PersonAsync();
        var organization = await organizer.OrganizationAsync();
        Reader[] readers =
        [
            new("the organizer", organizer.Client), new("a member", member.Client), new("somebody invited", invited.Client),
            .. await SignedInAsync()
        ];

        async Task<Thing> AskAsync(string audience, bool publish = true)
        {
            var poll = await organizer.MakeAsync(
                Polls,
                new
                {
                    question = "Shall we meet on Saturdays?",
                    votingType = "SingleChoice",
                    audience,
                    organizationId = organization.Id,
                    inviteeUserIds = audience == "Invited" ? new[] { invited.Id } : null,
                    options = new[] { new { label = "Yes" }, new { label = "No" } },
                    publish
                },
                "pollId");

            return await CountedAsync(organizer, "poll", poll, $"{Polls}/{poll}");
        }

        await member.JoinAsync(organization);

        (await OpensForAsync(await AskAsync("Public", publish: false), readers))
            .Should().Equal(["the organizer"], "it is a draft");
        (await OpensForAsync(await AskAsync("OrganizationMembers"), readers)).Should().Equal("the organizer", "a member");
        (await OpensForAsync(await AskAsync("Invited"), readers)).Should().Equal("the organizer", "somebody invited");

        var poll = await AskAsync("Public");
        (await OpensForAsync(poll, readers)).Should().Equal(NamesOf(readers));

        await organizer.SendAsync($"{poll.Page}/cancel", new { });
        (await OpensForAsync(poll, readers)).Should().Equal(["the organizer"], "it was called off");
    }

    // ── What was put away ────────────────────────────────────────────────────────────────────

    /// <summary>What they agreed is theirs too: its page still opens for them.</summary>
    [Theory]
    [InlineData("housing")]
    [InlineData("marketplace")]
    public async Task What_was_put_away_is_still_there_for_whoever_dealt_with_it(string kind)
    {
        var owner = await PersonAsync();
        var dealt = await PersonAsync();
        var page = await CountedAsync(owner, kind, await PublishAsync(owner, kind));
        Reader[] readers =
            [new("whoever put it up", owner.Client), new("whoever dealt with them", dealt.Client), .. await SignedInAsync()];

        _ = kind == "housing" ? await dealt.AskToViewAsync(page.Id) : await dealt.MakeOfferAsync(page.Id);
        await owner.SendAsync($"{page.Page}/archive", new { });

        (await OpensForAsync(page, readers)).Should().Equal("whoever put it up", "whoever dealt with them", Staff);
    }

    [Theory]
    [InlineData("event")]
    [InlineData("provider")]
    public async Task What_is_only_kept_is_read_by_whoever_opens_it_and_nothing_more(string kind)
    {
        var owner = await PersonAsync();
        var page = await CountedAsync(owner, kind, await PublishAsync(owner, kind));
        Reader[] readers = [new("whoever put it up", owner.Client), .. await SignedInAsync()];

        if (kind == "event")
        {
            await owner.SendAsync($"{page.Page}/archive", new { });
        }
        else
        {
            await DataAsync(await owner.Client.PutAsJsonAsync($"{page.Page}/status", new { status = "Archived" }, JsonOptions));
        }

        (await OpensForAsync(page, readers, onlyToRead: true)).Should().Equal("whoever put it up", Staff);
    }

    /// <summary>
    /// Whoever applied keeps the page as a record of what they applied for. Applying, saving and reporting are for those
    /// who find the job, and so are these.
    /// </summary>
    [Fact]
    public async Task A_job_that_was_put_away_is_only_read_by_whoever_applied()
    {
        var recruiter = await PersonAsync();
        var applicant = await PersonAsync();
        var job = await CountedAsync(recruiter, "job", await PublishAsync(recruiter, "job"));
        var team = new Reader("whoever put it up", recruiter.Client);
        var applied = new Reader("whoever applied", applicant.Client);
        var others = await SignedInAsync();

        await applicant.SendAsync($"{job.Page}/apply", new { });
        await recruiter.SendAsync($"{job.Page}/archive", new { });

        (await OpensForAsync(job, [team, .. others])).Should().Equal("whoever put it up", Staff);
        (await OpensForAsync(job, [applied], onlyToRead: true)).Should().Equal("whoever applied");
    }

    // ── What somebody did before it closed ───────────────────────────────────────────────────

    /// <summary>It stays theirs to take back, and what they are answered says no more about the page than the page does.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task What_somebody_did_while_a_page_was_open_is_theirs_to_take_back(string kind)
    {
        var owner = await OwnerAsync(kind);
        var page = await CountedAsync(owner, kind, await PublishAsync(owner, kind));
        var person = await PersonAsync();
        var reader = new Reader("whoever reacted and saved it", person.Client);

        await person.SendAsync(page.Reactions, Like);
        await person.SendAsync(Bookmarks, page.Saved);
        (await NumbersAsync(reader, page)).Should().Be((2, 1));

        await TakeDownAsync(owner, kind, page.Id);

        await AnswersAsForNothingAsync(person.Client, Thing.NumbersOf(kind), page.Id);
        await RefusesAsForNothingAsync(person.Client, HttpMethod.Post, Thing.ReactionsOf(kind), page.Id, Like);

        var left = (await DataAsync(await person.Client.DeleteAsync($"{page.Reactions}/like"))).GetProperty("summary");
        left.GetProperty("totalCount").GetInt32().Should().Be(0, "how many others there are is on the page");
        left.GetProperty("viewerReactions").GetArrayLength().Should().Be(0);
        await DataAsync(await person.Client.DeleteAsync($"{Bookmarks}/{kind}/{page.Id}"));
        (await SavedAsync(person)).Should().Be(0);

        await PutBackAsync(owner, kind, page.Id);

        (await NumbersAsync(reader, page)).Should().Be((1, 0), "theirs is gone and the other one is still there");
        await TakesPartAsync(reader, page);
    }

    /// <summary>One of them closed after it was saved. It keeps its place, like one that was deleted, and says nothing.</summary>
    [Fact]
    public async Task A_list_of_saved_things_goes_on_and_shows_only_what_still_opens()
    {
        var author = await PersonAsync();
        var reader = await PersonAsync();
        await FollowAsync(reader, author);

        var words = new Dictionary<string, Guid>();

        async Task<string> SavedPostAsync(string visibility)
        {
            var said = PublishedThingsTestDriver.UniqueWords();
            words[said] = await author.MakeAsync(
                Pages["post"].TrimEnd('/'),
                new { body = said, category = "Traffic", urgency = "Normal", visibility, publish = true },
                "postId");
            await reader.SendAsync(Bookmarks, Thing.SaveOf("post", words[said]));

            return said;
        }

        var stays = await SavedPostAsync("Public");
        var taken = await SavedPostAsync("Public");
        var forFollowers = await SavedPostAsync("Followers");
        var home = await PublishAsync(author, "housing");
        await reader.SendAsync(Bookmarks, Thing.SaveOf("housing", home));

        (await ShownAmongSavedAsync(reader, words.Keys)).Should().Equal(stays, taken, forFollowers);

        await TakeDownAsync(author, "post", words[taken]);
        await TakeDownAsync(author, "housing", home);
        await DataAsync(await reader.Client.DeleteAsync($"{Community}/follows/{author.Id}?targetType=member"));

        (await ShownAmongSavedAsync(reader, words.Keys)).Should().Equal(stays);
        (await SavedAsync(reader)).Should().Be(4, "each is still theirs to take off the list");

        await TakeOffTheListAsync(reader, "post", words[taken]);
        await TakeOffTheListAsync(reader, "housing", home);
        (await SavedAsync(reader)).Should().Be(2);

        await PutBackAsync(author, "post", words[taken]);
        await FollowAsync(reader, author);
        (await ShownAmongSavedAsync(reader, words.Keys)).Should().Equal(stays, forFollowers);
    }

    /// <summary>A guide and a business have a save button of their own.</summary>
    [Theory]
    [InlineData("guide")]
    [InlineData("provider")]
    public async Task A_save_button_of_their_own_asks_the_same(string kind)
    {
        var owner = await PersonAsync();
        var earlier = await PersonAsync();
        var later = await PersonAsync();
        var page = await PublishAsync(owner, kind);
        var button = $"{Pages[kind]}{{0}}/bookmark";

        await DataAsync(await earlier.Client.PutAsync(AddressOf(button, page), null));
        await TakeDownAsync(owner, kind, page);

        await RefusesAsForNothingAsync(later.Client, HttpMethod.Put, button, page, new { });
        (await SavedAsync(later)).Should().Be(0);

        await DataAsync(await earlier.Client.DeleteAsync(AddressOf(button, page)));
        (await SavedAsync(earlier)).Should().Be(0, "it was theirs to take off the list");

        await PutBackAsync(owner, kind, page);
        await DataAsync(await later.Client.PutAsync(AddressOf(button, page), null));
        (await SavedAsync(later)).Should().Be(1);
    }

    // ── Who hears of it ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_author_hears_of_a_reaction_from_whoever_they_wrote_for()
    {
        var author = await PersonAsync();
        var follower = await PersonAsync();
        var stranger = await PersonAsync();
        var post = await author.PostWithPhotoAsync("Followers");
        await FollowAsync(follower, author);

        await RefusesAsForNothingAsync(stranger.Client, HttpMethod.Post, Thing.ReactionsOf("post"), post.Id, Like);
        await Factory.DrainOutboxAsync();
        (await ReactionsToldAsync(author)).Should().Be(0);

        await follower.SendAsync(AddressOf(Thing.ReactionsOf("post"), post.Id), Like);
        await Factory.DrainOutboxAsync();
        (await ReactionsToldAsync(author)).Should().Be(1);
    }

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Something people react to, save and share, and the page that says who may open it.</summary>
    private sealed record Thing(string Kind, Guid Id, string Page)
    {
        public string Reactions => AddressOf(ReactionsOf(Kind), Id);

        public string Numbers => AddressOf(NumbersOf(Kind), Id);

        public string Shares => AddressOf(SharesOf(Kind), Id);

        public object Saved => SaveOf(Kind, Id);

        public static string ReactionsOf(string kind) => $"{Community}/content/{kind}/{{0}}/reactions";

        public static string NumbersOf(string kind) => $"{Community}/content/{kind}/{{0}}/engagement";

        public static string SharesOf(string kind) => $"{Community}/content/{kind}/{{0}}/shares";

        public static object SaveOf(string kind, Guid id) => new { contentType = kind, contentId = id };
    }

    /// <summary>
    /// The names of those a page opens for. They read its numbers, and react to it, save it and share it. To anybody
    /// else each of these answers as it does for something that was never there.
    /// </summary>
    private static async Task<List<string>> OpensForAsync(Thing thing, Reader[] readers, bool onlyToRead = false)
    {
        var opensFor = await GotByAsync(readers, thing.Page);

        foreach (var reader in readers)
        {
            if (!opensFor.Contains(reader.Name))
            {
                await IsNotThereForAsync(reader, thing);
            }
            else if (onlyToRead)
            {
                (await NumbersAsync(reader, thing)).Total.Should().Be(1, "{0} reads the numbers", reader.Name);
                await IsRefusedAsForNothingAsync(reader, thing);
            }
            else
            {
                await TakesPartAsync(reader, thing);
            }
        }

        return opensFor;
    }

    /// <summary>Each of them works, and is taken back again. A share is not: it was passed on.</summary>
    private static async Task TakesPartAsync(Reader reader, Thing thing)
    {
        var person = new ListingPerson(Guid.Empty, reader.Name, reader.Client);

        (await NumbersAsync(reader, thing)).Total.Should().Be(1, "{0} reads the numbers", reader.Name);

        await person.SendAsync(thing.Reactions, Like);
        (await NumbersAsync(reader, thing)).Total.Should().Be(2, "{0} reacted", reader.Name);
        await DataAsync(await reader.Client.DeleteAsync($"{thing.Reactions}/like"));

        await person.SendAsync(Bookmarks, thing.Saved);
        await TakeOffTheListAsync(person, thing.Kind, thing.Id);

        await person.SendAsync(thing.Shares, Share);
    }

    private static async Task IsNotThereForAsync(Reader reader, Thing thing)
    {
        using var _ = new AssertionScope(reader.Name);

        await AnswersAsForNothingAsync(reader.Client, Thing.NumbersOf(thing.Kind), thing.Id);
        await IsRefusedAsForNothingAsync(reader, thing);
    }

    private static async Task IsRefusedAsForNothingAsync(Reader reader, Thing thing)
    {
        using var _ = new AssertionScope(reader.Name);

        await RefusesAsForNothingAsync(reader.Client, HttpMethod.Post, Thing.ReactionsOf(thing.Kind), thing.Id, Like);
        await RefusesAsForNothingAsync(reader.Client, HttpMethod.Post, Thing.SharesOf(thing.Kind), thing.Id, Share);

        // The address of a save is the same for everything. What it is about is in the request.
        var nothing = Guid.NewGuid();
        var refusal = await AnswerAsync(reader.Client, HttpMethod.Post, Bookmarks, thing.Id, thing.Saved);
        refusal.Should().StartWith("404 ", "a save is about nothing");
        refusal.Should().Be(await AnswerAsync(
            reader.Client, HttpMethod.Post, Bookmarks, nothing, Thing.SaveOf(thing.Kind, nothing)));
    }

    /// <summary>How many reactions there are, and how many of them are the reader's own.</summary>
    private static async Task<(int Total, int Own)> NumbersAsync(Reader reader, Thing thing)
    {
        var reactions = (await DataAsync(await reader.Client.GetAsync(thing.Numbers))).GetProperty("reactions");

        return (
            reactions.GetProperty("totalCount").GetInt32(),
            reactions.GetProperty("viewerReactions").EnumerateArray().Count(key => key.GetString() == "like"));
    }

    /// <summary>How many things somebody has on their list.</summary>
    private static async Task<int> SavedAsync(ListingPerson person) =>
        (await SavedListAsync(person)).GetArrayLength();

    /// <summary>Which of these words somebody reads on their list of saved things.</summary>
    private static async Task<List<string>> ShownAmongSavedAsync(ListingPerson person, IEnumerable<string> words)
    {
        var list = (await SavedListAsync(person)).GetRawText();

        return [.. words.Where(said => list.Contains(said, StringComparison.Ordinal))];
    }

    private static async Task<JsonElement> SavedListAsync(ListingPerson person) =>
        (await person.GetAsync($"{Community}/feeds/saved?limit=50")).GetProperty("items");

    private static async Task TakeOffTheListAsync(ListingPerson person, string kind, Guid thing) =>
        await DataAsync(await person.Client.DeleteAsync($"{Bookmarks}/{kind}/{thing}"));

    private async Task<int> ReactionsToldAsync(ListingPerson author) =>
        (await Factory.NoticesAsync(author.Id))
        .Count(notice => notice.TemplateKey == NotificationTemplateKeys.CommunityReaction);

    // ── People, and what they say ────────────────────────────────────────────────────────────

    /// <summary>Whoever put it up finds it useful, so that its numbers are not those of something nobody reacted to.</summary>
    private static async Task<Thing> CountedAsync(ListingPerson owner, string kind, Guid id, string? page = null)
    {
        var thing = new Thing(kind, id, page ?? Pages[kind] + id);
        await owner.SendAsync(thing.Reactions, new { reactionKey = "useful" });

        return thing;
    }

    private static Task<Guid> SayAsync(ListingPerson writer, string thread) =>
        writer.MakeAsync(thread, new { body = "I was there last year." }, "commentId");

    private static Task FollowAsync(ListingPerson person, ListingPerson author) =>
        person.SendAsync($"{Community}/follows/{author.Id}", new { targetType = "member" });
}
