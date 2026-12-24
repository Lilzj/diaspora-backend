using System.Linq.Expressions;
using System.Net;
using Diaspora.Contracts.Media.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Media.Extensibility.Access;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;
using static Diaspora.IntegrationTests.Common.PagePicturesTestDriver;
using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Whoever may read a page also sees its pictures (23 Dec 2026).
/// <para>
/// An upload is private until the module whose page shows it says who may read it. Homes, listings and businesses said
/// so and no other kind of page did, so the cover of a public event was refused to everybody but the member who had
/// uploaded it. That member saw it, which is why nobody noticed.
/// </para>
/// <para>
/// So nothing here is asked as the uploader alone. Every step asks another member too, and a request without a token,
/// which is how the app loads the pictures of events and organizations.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class PagePicturesTests : PooledIdentityTestBase
{
    private const string Media = "/api/v1/media";

    public PagePicturesTests(CustomWebApplicationFactory factory) : base(factory) { }

    public static TheoryData<string> PagesForAnybody => new(OpenToAnybody);

    public static TheoryData<string> PagesForMembers => new(OpenToMembers);

    // ── An open page ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(PagesForAnybody))]
    public async Task Another_member_sees_the_picture_and_so_does_a_request_without_a_token(string kind)
    {
        var page = await (await PersonAsync()).MakeAsync(kind);

        (await OpensForAsync(page, await OthersAsync())).Should().Equal("a stranger", "staff", "no token");
    }

    /// <summary>The page asks who is reading, so its picture does as well.</summary>
    [Theory]
    [MemberData(nameof(PagesForMembers))]
    public async Task Another_member_sees_the_picture_on_a_page_that_needs_an_account(string kind)
    {
        var page = await (await PersonAsync()).MakeAsync(kind);

        (await OpensForAsync(page, await OthersAsync())).Should().Equal("a stranger", "staff");
    }

    // ── A page that closes and opens again ───────────────────────────────────────────────────

    [Fact]
    public async Task The_picture_of_an_event_opens_and_closes_with_it()
    {
        var organizer = await PersonAsync();
        var member = await PersonAsync();
        var organization = await organizer.OrganizationAsync();
        var membership = await member.JoinAsync(organization);
        var gathering = await organizer.EventAsync(organization.Id, publish: false);
        var others = await OthersAsync();
        Reader[] readers = [new("the organizer", organizer.Client), new("a member", member.Client), .. others];

        (await OpensForAsync(gathering, readers)).Should().Equal(["the organizer", "staff"], "it is a draft");

        await organizer.DoAsync(gathering, "publish");
        (await OpensForAsync(gathering, readers)).Should().Equal(NamesOf(readers), "it is public");

        await organizer.ShowToAsync(gathering, "MembersOnly");
        (await OpensForAsync(gathering, readers)).Should().Equal("the organizer", "a member", "staff");

        await DataAsync(await organizer.Client.DeleteAsync($"{organization.Path}/members/{membership}"));
        (await OpensForAsync(gathering, readers)).Should().Equal(["the organizer", "staff"], "nobody else belongs to it now");

        await organizer.ShowToAsync(gathering, "Unlisted");
        (await OpensForAsync(gathering, readers)).Should().Equal(NamesOf(readers), "whoever has the link may open it");

        await organizer.ShowToAsync(gathering, "Private");
        (await OpensForAsync(gathering, readers)).Should().Equal("the organizer", "staff");

        await organizer.ShowToAsync(gathering, "Public");
        await ChangeAsync<CommunityEvent>(
            row => row.Id == CommunityEventId.From(gathering.Id), row => row.Hide("Reported.", null, DateTimeOffset.UtcNow));
        (await OpensForAsync(gathering, readers)).Should().Equal(["the organizer", "staff"], "staff took it down");

        await ChangeAsync<CommunityEvent>(
            row => row.Id == CommunityEventId.From(gathering.Id), row => row.Clear(null, DateTimeOffset.UtcNow));
        (await OpensForAsync(gathering, readers)).Should().Equal(NamesOf(readers), "staff put it back");

        await organizer.DoAsync(gathering, "archive");
        (await OpensForAsync(gathering, readers)).Should().Equal(["the organizer", "staff"], "it was put away");

        await DataAsync(await organizer.Client.DeleteAsync(gathering.Path));
        (await OpensForAsync(gathering, others)).Should().BeEmpty("it was deleted");
    }

    [Fact]
    public async Task The_picture_of_an_organization_opens_and_closes_with_it()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var invited = await PersonAsync();
        var organization = await owner.OrganizationAsync(publish: false);
        var others = await OthersAsync();
        Reader[] readers =
        [
            new("the owner", owner.Client), new("a member", member.Client), new("somebody invited", invited.Client), .. others
        ];

        (await OpensForAsync(organization, readers)).Should().Equal(["the owner", "staff"], "it is a draft");

        await owner.DoAsync(organization, "publish");
        (await OpensForAsync(organization, readers)).Should().Equal(NamesOf(readers), "it is public");

        var membership = await member.JoinAsync(organization);
        var invitation = (await DataAsync(await owner.PostAsync(
                $"{organization.Path}/members/invitations", new { memberUserId = invited.Id })))
            .GetProperty("membershipId").GetGuid();
        await owner.ShowToAsync(organization, "Private");
        (await OpensForAsync(organization, readers)).Should().Equal(
            ["the owner", "a member", "somebody invited", "staff"], "an invitation is answered on the page");

        await DataAsync(await invited.PostAsync(
            $"{organization.Path}/members/{invitation}/decision", new { approve = false }));
        (await OpensForAsync(organization, readers)).Should().Equal("the owner", "a member", "staff");

        await DataAsync(await owner.Client.DeleteAsync($"{organization.Path}/members/{membership}"));
        (await OpensForAsync(organization, readers)).Should().Equal(["the owner", "staff"], "the member was removed");

        await owner.ShowToAsync(organization, "Public");
        await ChangeAsync<Organization>(
            row => row.Id == OrganizationId.From(organization.Id), row => row.Hide("Reported.", null, DateTimeOffset.UtcNow));
        (await OpensForAsync(organization, readers)).Should().Equal(["the owner", "staff"], "staff took it down");

        await ChangeAsync<Organization>(
            row => row.Id == OrganizationId.From(organization.Id), row => row.Clear(null, DateTimeOffset.UtcNow));
        (await OpensForAsync(organization, readers)).Should().Equal(NamesOf(readers), "staff put it back");

        await owner.DoAsync(organization, "archive");
        (await OpensForAsync(organization, readers)).Should().Equal(["the owner", "staff"], "it was put away");
    }

    [Fact]
    public async Task The_picture_of_a_guide_opens_and_closes_with_it()
    {
        var author = await PersonAsync();
        var guide = await author.GuideAsync(publish: false);
        Reader[] readers = [new("the author", author.Client), .. await OthersAsync()];

        (await OpensForAsync(guide, readers)).Should().Equal(["the author", "staff"], "it is a draft");

        await author.DoAsync(guide, "publish");
        (await OpensForAsync(guide, readers)).Should().Equal(NamesOf(readers), "it is public");

        await ChangeAsync<Guide>(
            row => row.Id == GuideId.From(guide.Id),
            row => row.Hide("Out of date.", null, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        (await OpensForAsync(guide, readers)).Should().Equal(["the author", "staff"], "staff took it down");

        await ChangeAsync<Guide>(
            row => row.Id == GuideId.From(guide.Id), row => row.Unhide().IsSuccess.Should().BeTrue());
        (await OpensForAsync(guide, readers)).Should().Equal(NamesOf(readers), "staff put it back");

        await author.WriteGuideAsync(guide.Id, visibility: "Private");
        (await OpensForAsync(guide, readers)).Should().Equal("the author", "staff");

        await author.WriteGuideAsync(guide.Id, visibility: "Unlisted");
        (await OpensForAsync(guide, readers)).Should().Equal(NamesOf(readers), "whoever has the link may open it");

        await author.DoAsync(guide, "archive");
        (await OpensForAsync(guide, readers)).Should().Equal(["the author", "staff"], "it was put away");
    }

    [Fact]
    public async Task The_picture_of_a_post_opens_and_closes_with_it()
    {
        var author = await PersonAsync();
        var follower = await PersonAsync();
        var others = await OthersAsync();
        Reader[] readers = [new("the author", author.Client), new("a follower", follower.Client), .. others];

        await DataAsync(await follower.PostAsync(
            $"/api/v1/community/follows/{author.Id}", new { targetType = "member" }));

        (await OpensForAsync(await author.PostWithPhotoAsync(publish: false), readers))
            .Should().Equal(["the author", "staff"], "it is a draft");
        (await OpensForAsync(await author.PostWithPhotoAsync("Followers"), readers))
            .Should().Equal("the author", "a follower");
        (await OpensForAsync(await author.PostWithPhotoAsync("Private"), readers))
            .Should().Equal("the author");

        var post = await author.PostWithPhotoAsync();
        (await OpensForAsync(post, readers)).Should().Equal("the author", "a follower", "a stranger", "staff");

        await ChangeAsync<CommunityPost>(
            row => row.Id == CommunityPostId.From(post.Id), row => row.HidePendingReview().IsSuccess.Should().BeTrue());
        (await OpensForAsync(post, readers)).Should().Equal(["the author", "staff"], "staff took it down");

        await ChangeAsync<CommunityPost>(
            row => row.Id == CommunityPostId.From(post.Id), row => row.RestoreFromModeration().IsSuccess.Should().BeTrue());
        (await OpensForAsync(post, readers)).Should().Equal(["the author", "a follower", "a stranger", "staff"], "staff put it back");

        await DataAsync(await author.Client.DeleteAsync(post.Path));
        (await OpensForAsync(post, others)).Should().BeEmpty("it was deleted");
    }

    /// <summary>
    /// A comment is read under what it is about, so its picture needs both. Its writer is not asked here: Media gives
    /// everybody their own uploads.
    /// </summary>
    [Fact]
    public async Task The_picture_of_a_comment_closes_with_the_comment_and_with_the_post_it_is_under()
    {
        var author = await PersonAsync();
        var writer = await PersonAsync();
        var post = await author.PostWithPhotoAsync();
        var comment = await writer.CommentAsync(post);
        Reader[] readers = [new("the author", author.Client), .. await OthersAsync()];

        (await OpensForAsync(comment, readers)).Should().Equal("the author", "a stranger", "staff");

        await ChangeAsync<Comment>(
            row => row.Id == CommentId.From(comment.Id), row => row.HidePendingReview().IsSuccess.Should().BeTrue());
        (await SeenByAsync(comment, readers)).Should().BeEmpty("staff took the comment down, and the thread leaves it out");

        await ChangeAsync<Comment>(
            row => row.Id == CommentId.From(comment.Id), row => row.RestoreFromModeration().IsSuccess.Should().BeTrue());
        await ChangeAsync<CommunityPost>(
            row => row.Id == CommunityPostId.From(post.Id), row => row.HidePendingReview().IsSuccess.Should().BeTrue());
        (await OpensForAsync(comment, readers)).Should().Equal(["the author", "staff"], "staff took the post down");

        await ChangeAsync<CommunityPost>(
            row => row.Id == CommunityPostId.From(post.Id), row => row.RestoreFromModeration().IsSuccess.Should().BeTrue());
        (await OpensForAsync(comment, readers)).Should().Equal(["the author", "a stranger", "staff"], "both are back");

        await DataAsync(await writer.Client.DeleteAsync($"/api/v1/community/comments/{comment.Id}"));
        (await SeenByAsync(comment, readers)).Should().BeEmpty("its writer deleted it");

        var left = (await author.GetAsync($"{post.Path}/comments")).GetProperty("comments").EnumerateArray().Single();
        left.GetProperty("isTombstoned").GetBoolean().Should().BeTrue();
        left.ToString().Should().NotContain(comment.Picture.ToString(), "its place in the thread says nothing any more");
    }

    [Fact]
    public async Task The_picture_of_a_shop_closes_with_it()
    {
        var owner = await PersonAsync();
        var shop = await owner.ShopAsync();
        Reader[] readers = [new("the owner", owner.Client), .. await OthersAsync()];

        (await OpensForAsync(shop, readers)).Should().Equal(NamesOf(readers));

        await ChangeAsync<SellerProfile>(
            row => row.Id == SellerProfileId.From(shop.Id),
            row => row.Close(DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        (await OpensForAsync(shop, readers)).Should().Equal("the owner", "staff");
    }

    // ── What the page does not show ──────────────────────────────────────────────────────────

    /// <summary>Its page still opens for everybody, so this is about what the page shows and not about who reads it.</summary>
    [Theory]
    [MemberData(nameof(PagesForAnybody))]
    public async Task A_picture_that_is_taken_off_its_page_closes(string kind)
    {
        var owner = await PersonAsync();
        var page = await owner.MakeAsync(kind);
        var others = await OthersAsync();

        (await OpensForAsync(page, others)).Should().Equal(NamesOf(others));

        await owner.TakeOffAsync(kind, page);

        (await GotByAsync(others, page.Path)).Should().Equal(NamesOf(others));
        (await SeenByAsync(page, others)).Should().BeEmpty();
    }

    [Fact]
    public async Task What_an_organization_sends_to_be_checked_stays_closed()
    {
        var owner = await PersonAsync();
        var organization = await owner.OrganizationAsync();
        var document = await owner.PictureAsync();
        var others = await OthersAsync();

        await DataAsync(await owner.PostAsync(
            $"{organization.Path}/verification", new { evidenceMediaIds = new[] { document } }));

        (await OpensForAsync(organization, others)).Should().Equal(NamesOf(others), "its logo is for everybody");
        (await SeenByAsync(organization with { Picture = document }, others)).Should().BeEmpty();
    }

    [Fact]
    public async Task What_somebody_sends_with_an_application_stays_closed()
    {
        var owner = await PersonAsync();
        var applicant = await PersonAsync();
        var employer = await owner.EmployerPageAsync();
        var certificate = await applicant.PictureAsync();
        var others = await OthersAsync();

        var job = (await DataAsync(await owner.PostAsync($"{Jobs}/", new
        {
            employerId = employer.Id,
            title = "Night nurse",
            description = "Three nights a week, and somebody shows you how it is done.",
            categoryKey = "healthcare",
            jobType = "FullTime",
            experienceLevel = "Mid",
            countryCode = "GB",
            cityName = "London",
            workplaceType = "OnSite"
        }))).GetProperty("jobId").GetGuid();
        await DataAsync(await owner.PostAsync($"{Jobs}/{job}/publish", new { openImmediately = true }));
        await DataAsync(await applicant.PostAsync($"{Jobs}/{job}/apply", new
        {
            coverLetter = "I have done this for six years.",
            attachments = new[] { new { kind = "Resume", mediaId = certificate, fileName = "My certificate.png" } }
        }));

        (await OpensForAsync(employer, others)).Should().Equal(NamesOf(others), "its logo is for everybody");
        (await SeenByAsync(employer with { Picture = certificate }, others)).Should().BeEmpty();
    }

    // ── A page that is not for everybody ─────────────────────────────────────────────────────

    /// <summary>
    /// The app loads a picture without a token, so the server cannot tell who is asking. For a page that is not public
    /// it asks for a link first, as it does for the photos in a conversation.
    /// </summary>
    [Fact]
    public async Task Somebody_who_may_read_a_private_page_gets_a_link_that_opens_its_picture_without_a_token()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var stranger = await PersonAsync();
        var organization = await owner.OrganizationAsync();
        var nobody = new Reader("no token", Factory.CreateClient());

        await member.JoinAsync(organization);
        await owner.ShowToAsync(organization, "Private");
        (await OpensForAsync(organization, nobody)).Should().BeEmpty();

        var link = (await DataAsync(await member.PostAsync($"{Media}/{organization.Picture}/signed-url", new { })))
            .GetProperty("url").GetString()!;
        (await GotByAsync([nobody], link)).Should().Equal("no token");

        (await stranger.PostAsync($"{Media}/{organization.Picture}/signed-url", new { }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── The next kind of page ────────────────────────────────────────────────────────────────

    /// <summary>What a file can be on without a module that opens it to anybody else, and why that is meant.</summary>
    private static readonly Dictionary<MediaOwnerType, string> KeptPrivate = new()
    {
        [MediaOwnerType.Unassigned] = "It is on nothing yet.",
        [MediaOwnerType.UserProfile] = "Media itself makes a picture public when a member puts it on their profile.",
        [MediaOwnerType.Verification] = "It was sent in to be checked, and is for those who check it.",
        [MediaOwnerType.GrantApplication] = "It was sent with an application, and is for those who decide on it.",
        [MediaOwnerType.Community] = "Nothing puts a file on one.",
        [MediaOwnerType.Location] = "Nothing puts a file on one.",
        [MediaOwnerType.AiRequest] = "Nothing puts a file on one.",
        [MediaOwnerType.Other] = "Nothing puts a file on one."
    };

    /// <summary>
    /// Whatever a file can be on has a module that says who else may see it, or a reason above to have none.
    /// <para>
    /// This asks the running app and not its source, so it does not matter how a module gives its answer.
    /// </para>
    /// </summary>
    [Fact]
    public void Whatever_a_file_can_be_on_says_who_else_may_see_it()
    {
        using var scope = Factory.Services.CreateScope();
        var answered = scope.ServiceProvider.GetRequiredService<MediaAccessPolicyRegistry>().ClaimedOwnerTypes;

        answered.Concat(KeptPrivate.Keys).Should().BeEquivalentTo(
            Enum.GetValues<MediaOwnerType>(),
            "each needs one of the two and not both: a policy, which for the files on a page is a PageMediaPolicy that "
            + "asks the page's own rule, or a reason in KeptPrivate. With neither, a picture is seen by the member who "
            + "uploaded it and by nobody else");
    }

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Somebody a test asks as. The name is what the test then says about them.</summary>
    private sealed record Reader(string Name, HttpClient Client);

    /// <summary>The names of those a page opens for. Whoever gets the page gets its picture, and nobody else does.</summary>
    private static async Task<List<string>> OpensForAsync(PicturedPage page, params Reader[] readers)
    {
        var opensFor = await GotByAsync(readers, page.Path);

        (await SeenByAsync(page, readers)).Should().Equal(opensFor, "whoever gets the page gets its picture, and nobody else");

        return opensFor;
    }

    /// <summary>The names of those who get the picture, whole and in the size a list shows.</summary>
    private static async Task<List<string>> SeenByAsync(PicturedPage page, params Reader[] readers)
    {
        var seenBy = await GotByAsync(readers, $"{Media}/{page.Picture}/content");

        (await GotByAsync(readers, $"{Media}/{page.Picture}/variants/medium")).Should().Equal(seenBy, "it is the same picture");

        return seenBy;
    }

    private static async Task<List<string>> GotByAsync(Reader[] readers, string path)
    {
        var got = new List<string>();

        foreach (var reader in readers)
        {
            var answer = await reader.Client.GetAsync(path);

            // A refusal and not a failure: a page that breaks would pass for one that is closed.
            answer.StatusCode.Should().BeOneOf(
                [HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound],
                "{0} asked for {1}",
                reader.Name,
                path);

            if (answer.StatusCode == HttpStatusCode.OK)
            {
                got.Add(reader.Name);
            }
        }

        return got;
    }

    private static IEnumerable<string> NamesOf(Reader[] readers) => readers.Select(reader => reader.Name);

    // ── People, and what staff decide ────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    /// <summary>The readers with nothing to do with a page: a member, a moderator, and a request without a token.</summary>
    private async Task<Reader[]> OthersAsync()
    {
        var stranger = await PersonAsync();
        var (_, staff) = await SignInAsRoleAsync("Moderator");

        return
        [
            new("a stranger", stranger.Client),
            new("staff", Factory.Person(staff).Client),
            new("no token", Factory.CreateClient())
        ];
    }

    /// <summary>
    /// What a decision on a moderation case does to a row, and a shop's closing, which only the deletion of its
    /// owner's account does. How a case is decided is each module's own test.
    /// </summary>
    private Task ChangeAsync<TRow>(Expression<Func<TRow, bool>> which, Action<TRow> change)
        where TRow : class =>
        Factory.ChangeAsync(async db => change(await db.Set<TRow>().AsSplitQuery().SingleAsync(which)));
}
