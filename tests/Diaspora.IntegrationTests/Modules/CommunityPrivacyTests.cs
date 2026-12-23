using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Bookmarks;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Feeds;
using Diaspora.Modules.Community.Domain.Follows;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Members;
using Diaspora.Modules.Community.Domain.Mentions;
using Diaspora.Modules.Community.Domain.Moderation;
using Diaspora.Modules.Community.Domain.Polls;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Domain.Reactions;
using Diaspora.Modules.Community.Domain.Shares;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.Modules.Community.Domain.Visibility;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Community — 21 Dec 2026, PR 4a.
/// <para>
/// A member's posts go for good, the thread with them (Q5); a comment others replied to stays as
/// "Comment deleted"; reactions, shares, bookmarks, follows and feeds go and every counter settles; a
/// confirmation of an alert, a poll vote and a report stay under the member's identifier; a post
/// published for an organisation stays with it (Q4) and one under review is held (Q13). Their name
/// leaves the community directory and other members' mentions of them. Nothing written afterwards
/// puts it back.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Community";
    private const string Root = "/api/v1/community";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
    [
        "posts published for an organisation, business or community",
        "posts under review",
        "comments under review",
        "reactions confirming or disputing an alert",
        "audience rules that posts which stay still use",
        "poll votes",
        "reports you filed",
        "moderation of your content",
    ];

    public CommunityPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_removes_what_the_member_published_and_did_and_settles_every_counter()
    {
        var world = await SeedAsync();
        var member = world.Member;

        var before = await PostCountersAsync(world.OthersPost);
        before.Should().Be(new Counters(Comments: 3, Reactions: 3, Shares: 1, Bookmarks: 2),
            "the member's two comments and the reply; their like and confirmation and a third member's like; "
            + "their share; their bookmark and the third member's");

        (await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters()
                .CountAsync(asset => asset.Id == MediaId.From(world.Photo))))
            .Should().Be(1, "the post's photo was claimed for it");

        var polls = await Factory.OwnedRowsAsync<Poll>();
        var options = await Factory.OwnedRowsAsync<PollOption>();
        var revisions = await Factory.OwnedRowsAsync<PostRevision>();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("posts").Should().Be((ErasureOutcome.Deleted, 3), "a published post, a draft and a deleted one");
        preview.Outcome("posts published for an organisation, business or community").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("posts under review").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("comments").Should().Be((ErasureOutcome.Deleted, 2), "one on their own post and one nobody answered");
        preview.Outcome("comments others replied to").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("reactions").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("reactions confirming or disputing an alert").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("shares").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("bookmarks").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("bookmark folders").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("follows").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("feed subscriptions").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("audience rules").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("audience rules that posts which stay still use").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("poll votes").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("reports you filed").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("your community profile").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("mentions of you in other members' posts and comments").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("moderation of your content").Should().Be((ErasureOutcome.NothingHeld, 0),
            "another member's report about their post is kept, and nobody told them of it");

        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");

        var erased = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(erased);

        // Their posts are gone for good — the deleted one too — with every owned row; two stay.
        (await Factory.ReadAsync(db => db.Set<CommunityPost>().IgnoreQueryFilters()
                .Where(post => post.AuthorId == UserId.From(member.Id))
                .Select(post => post.Id)
                .ToListAsync()))
            .Should().BeEquivalentTo([world.HiddenPost, world.OrganisationPost]);

        (await Factory.ReadAsync(db => db.Set<CommunityPost>().IgnoreQueryFilters()
                .CountAsync(post => post.Id == world.PollPost || post.Id == world.Draft || post.Id == world.DeletedPost)))
            .Should().Be(0);

        (await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters()
                .CountAsync(asset => asset.Id == MediaId.From(world.Photo))))
            .Should().Be(0, "the post's photo was erased before the post went: its file and its row");

        (await Factory.OwnedRowsAsync<Poll>()).Should().Be(polls - 1, "the purged post's poll went with it");
        (await Factory.OwnedRowsAsync<PollOption>()).Should().Be(options - 2, "and its two options");
        (await Factory.OwnedRowsAsync<PostRevision>()).Should().Be(revisions - 2,
            "and the revisions of the two that were published; the draft had none");

        // Q5: the thread went with the post, everybody's rows on it included.
        (await Factory.ReadAsync(db => db.Set<Comment>().CountAsync(comment => comment.Id == world.OthersCommentOnPurged)))
            .Should().Be(0, "another member's comment on the purged post goes with it");
        (await Factory.ReadAsync(db => db.Set<Reaction>().CountAsync(reaction =>
                reaction.Content.Type == CommunityContentType.Post && reaction.Content.Id == world.PollPost.Value)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<CommunityBookmark>().CountAsync(bookmark =>
                bookmark.Content.Type == CommunityContentType.Post && bookmark.Content.Id == world.PollPost.Value)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<Share>().CountAsync(share =>
                share.Content.Type == CommunityContentType.Post && share.Content.Id == world.PollPost.Value)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<PollVote>().CountAsync(vote => vote.VoterId == UserId.From(world.Other.Id))))
            .Should().Be(0, "the other member's vote was on the purged poll");
        (await Factory.ReadAsync(db => db.Set<ContentReport>().CountAsync(report =>
                report.Content.Type == CommunityContentType.Post && report.Content.Id == world.PollPost.Value)))
            .Should().Be(1, "a report about the purged post is the safety team's and stays");

        // Comments: one that nothing answered is gone; one somebody answered is a placeholder.
        (await Factory.ReadAsync(db => db.Set<Comment>().CountAsync(comment => comment.Id == world.UnansweredComment)))
            .Should().Be(0);

        var placeholder = await Factory.ReadAsync(db => db.Set<Comment>().AsNoTracking()
            .SingleAsync(comment => comment.Id == world.AnsweredComment));

        placeholder.Body.Value.Should().Be("Comment deleted");
        placeholder.Status.Should().Be(CommentStatus.Deleted);
        placeholder.Mentions.Should().BeEmpty();
        placeholder.AuthorId.Should().Be(UserId.From(member.Id));
        placeholder.ReplyCount.Should().Be(1, "the reply beneath it stays");

        (await Factory.ReadAsync(db => db.Set<Comment>().AsNoTracking()
                .Where(comment => comment.AuthorId == UserId.From(member.Id))
                .Select(comment => comment.Body.Value)
                .ToListAsync()))
            .Should().NotContain(body => body.Contains("Meet at the bridge", StringComparison.Ordinal),
                "no word the member wrote is left in the table");

        var thread = await ThreadAsync(world.Other.Client, world.OthersPost);
        thread.Should().Contain(world.ReplyToAnswered.Value, "the thread still returns the replies");

        // Counters: what the member took away comes off, and nothing else does.
        (await PostCountersAsync(world.OthersPost)).Should().Be(
            new Counters(Comments: 1, Reactions: 2, Shares: 0, Bookmarks: 1),
            "two comments, the like, the share and the bookmark came off; the confirmation and the third "
            + "member's like and bookmark stay");

        var summary = await Factory.ReadAsync(db => db.Set<ReactionSummary>().AsNoTracking()
            .SingleAsync(row => row.ContentKey == ContentReference.Create(CommunityContentType.Post, world.OthersPost.Value).Key));
        summary.CountOf("like").Should().Be(1, "the third member's");
        summary.CountOf("confirmed").Should().Be(1);

        // Poll totals do not move: the member's vote stays under their identifier.
        var poll = await Factory.ReadAsync(db => db.Set<CommunityPost>().AsNoTracking()
            .SingleAsync(post => post.Id == world.OthersPost));
        poll.Poll!.TotalVotes.Should().Be(1);
        poll.ConfirmationCount.Should().Be(1, "a confirmation of an alert stays");
        (await Factory.ReadAsync(db => db.Set<PollVote>().CountAsync(vote => vote.VoterId == UserId.From(member.Id))))
            .Should().Be(1);

        // Everything else that was only theirs is gone; the rule another member's post uses stays.
        (await HeldAboutAsync(member.Id)).Should().Be(new Held(0, 0, 0, 0, 0, 0, 0));
        (await Factory.ReadAsync(db => db.Set<VisibilityRule>().AsNoTracking()
                .Where(rule => rule.OwnerId == UserId.From(member.Id))
                .Select(rule => rule.Id)
                .ToListAsync()))
            .Should().Equal(world.RuleInUse);

        // The cached name, and the member's name in another member's post.
        var profile = await Factory.ReadAsync(db => db.Set<CommunityMember>().AsNoTracking()
            .SingleAsync(row => row.UserId == UserId.From(member.Id)));
        profile.DisplayName.Should().Be("Deleted member");
        profile.CountryCode.Should().BeNull();

        var mentioning = await Factory.ReadAsync(db => db.Set<CommunityPost>().AsNoTracking()
            .SingleAsync(post => post.Id == world.OthersPost));
        mentioning.Mentions.Should().ContainSingle().Which.Target.Should().Match<MentionTarget>(target =>
            target.Type == MentionTargetType.Unresolved && target.TargetId == null && target.DisplayName == null
            && target.Handle == "amara");

        // The directory row stays so that the member can still be reported, as a person.
        var reported = await world.Third.Client.PostAsJsonAsync($"{Root}/reports", new
        {
            contentType = "member",
            contentId = member.Id,
            reason = "harassment",
            description = "Before they left."
        }, JsonOptions);
        reported.IsSuccessStatusCode.Should().BeTrue(await reported.Content.ReadAsStringAsync());

        // A member who only engaged with what stays is untouched.
        (await HeldAboutAsync(world.Third.Id)).Should().Be(world.ThirdHeld);
        world.ThirdHeld.Should().Be(new Held(1, 0, 1, 0, 1, 0, 0));

        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);
    }

    [Fact]
    public async Task A_second_erasure_reports_only_what_stays_and_a_member_who_held_nothing_reports_nothing()
    {
        var world = await SeedAsync();

        var first = await Factory.EraseModuleAsync(Module, world.Member.Id);
        var again = await Factory.EraseModuleAsync(Module, world.Member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();

        again.Where(result => KeptDataSets.Contains(result.DataSet))
            .Select(result => (result.DataSet, result.Outcome, result.RecordsAffected))
            .Should().Equal(first.Where(result => KeptDataSets.Contains(result.DataSet))
                .Select(result => (result.DataSet, result.Outcome, result.RecordsAffected)),
                "what stays is still held, and reported the same on every run");

        // A member who did nothing here holds only the directory's copy of their name.
        var (_, auth) = await RegisterAndVerifyAsync();
        await Factory.DrainOutboxAsync();

        var fresh = await Factory.EraseModuleAsync(Module, auth.User.Id);

        fresh.Where(result => result.DataSet != "your community profile").ToList().ShouldHoldNothing();
        fresh.Outcome("your community profile").Should().Be((ErasureOutcome.Anonymized, 1));

        (await Factory.EraseModuleAsync(Module, auth.User.Id)).ShouldHoldNothing();
    }

    /// <summary>
    /// A count that rose with every report told a member how often they had been reported, whether staff had
    /// found anything wrong or not. Nothing else on the platform tells them.
    /// </summary>
    [Fact]
    public async Task A_member_is_shown_only_the_decisions_they_were_told_of()
    {
        var author = await MemberAsync();
        var reporter = await MemberAsync();
        var moderator = Guid.NewGuid();

        var waiting = await PostAsync(author.Client, "Reported, and nobody has looked yet.");
        var fine = await PostAsync(author.Client, "Reported, and there was nothing wrong with it.");
        var back = await PostAsync(author.Client, "Hidden, and put back.");
        await ReportAsync(reporter.Client, waiting, "Not true.");
        await ReportAsync(reporter.Client, fine, "Not true either.");
        await DecideAsync(author.Id, fine, ModerationActionType.Approve, moderator, "Nothing wrong with it.");
        await DecideAsync(author.Id, fine, ModerationActionType.Pin, moderator, "Useful to everybody.");

        (await Factory.PreviewModuleAsync(Module, author.Id)).Outcome("moderation of your content")
            .Should().Be((ErasureOutcome.NothingHeld, 0), "they were told of none of it");
        (await Factory.ExportModuleAsync(Module, author.Id)).Records("moderation of your content").Should().BeEmpty();

        await DecideAsync(author.Id, back, ModerationActionType.Hide, moderator, "It gives somebody's address.");
        await DecideAsync(author.Id, back, ModerationActionType.Restore, moderator, "The address is a shop's.");

        var preview = await Factory.PreviewModuleAsync(Module, author.Id);
        preview.Outcome("moderation of your content").Should().Be((ErasureOutcome.Retained, 2));
        preview.Result("moderation of your content").Reason.Should().Be(
            "Kept for 12 months for complaints and legal claims, then deleted.");

        // The download says what was decided and why, as their notices did, and not who decided it.
        var sections = await Factory.ExportModuleAsync(Module, author.Id);
        sections.Records("moderation of your content")
            .Select(record => (record["contentId"], record["decision"], record["reason"]))
            .Should().Equal(
                (back.Value, "Hide", "It gives somebody's address."),
                (back.Value, "Restore", "The address is a shop's."));
        sections.AllValues().Should().NotContain(moderator.ToString()).And.NotContain(reporter.Id.ToString());

        // Counted or not, all of it stays for the safety team.
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, author.Id));
        (await Factory.ReadAsync(db => db.Set<ModerationDecision>().CountAsync(row => row.ContentAuthorId == author.Id)))
            .Should().Be(4);
        (await Factory.ReadAsync(db => db.Set<ContentReport>().CountAsync(row => row.ContentAuthorId == author.Id)))
            .Should().Be(2);
    }

    [Fact]
    public async Task Two_erased_members_who_reported_the_same_post_both_keep_their_report()
    {
        var author = await MemberAsync();
        var first = await MemberAsync();
        var second = await MemberAsync();

        var post = await PostAsync(author.Client, "A checkpoint on the ring road.");

        await ReportAsync(first.Client, post, "Not where it says.");
        await ReportAsync(second.Client, post, "Gone since this morning.");

        await Factory.EraseModuleAsync(Module, first.Id);
        await Factory.EraseModuleAsync(Module, second.Id);
        await Factory.EraseAccountAsync(first.Id);
        await Factory.EraseAccountAsync(second.Id);

        var reports = await Factory.ReadAsync(db => db.Set<ContentReport>().AsNoTracking()
            .Where(report => report.Content.Type == CommunityContentType.Post && report.Content.Id == post.Value)
            .ToListAsync());

        reports.Should().HaveCount(2, "kept under their identifiers, which no unique index can collide on");
        reports.Select(report => report.Description).Should().BeEquivalentTo(
            ["Not where it says.", "Gone since this morning."], "the description stays word for word (Q12)");
        reports.Select(report => report.ReporterId).Should().BeEquivalentTo(
            [UserId.From(first.Id), UserId.From(second.Id)]);
    }

    [Fact]
    public async Task Export_gives_back_what_the_member_published_and_did_and_withholds_the_safety_records()
    {
        var world = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        var posts = sections.Records("posts");
        posts.Should().HaveCount(5, "every post they wrote, the deleted one included");
        posts.Select(post => post["status"]).Should().Contain("Deleted");
        posts.Should().Contain(post => (string?)post["body"] == "Who is going to the town hall?"
            && post["poll"] is Dictionary<string, object?>);

        sections.Records("post revisions").Should().NotBeEmpty();

        var comments = sections.Records("comments");
        comments.Should().HaveCount(3);
        comments.Should().Contain(comment => (string?)comment["body"] == "Meet at the bridge, @kofi.");

        sections.Records("reactions").Select(reaction => reaction["reaction"]).Should().BeEquivalentTo(["like", "confirmed"]);
        sections.Records("shares").Should().ContainSingle().Which["destination"].Should().Be("whatsapp");
        sections.Records("bookmarks").Should().ContainSingle().Which["folder"].Should().Be("Later");
        sections.Records("bookmark folders").Should().ContainSingle().Which["name"].Should().Be("Later");
        sections.Records("follows").Should().ContainSingle().Which["target"].Should().Be("Amara Okafor",
            "a member they follow is named as the platform shows them, not by identifier");
        sections.Records("feed subscriptions").Should().ContainSingle().Which["label"].Should().Be("Mine");
        sections.Records("poll votes").Should().ContainSingle().Which["option"].Should().Be("Yes");
        sections.Records("reports you filed").Should().ContainSingle().Which["description"].Should().Be("Out of date.");
        sections.Records("audience rules").Should().HaveCount(2);

        foreach (var withheld in new[]
                 {
                     "automated reviews of your content", "moderators' notes on reports", "reports about your content"
                 })
        {
            var section = sections.Should().ContainSingle(candidate => candidate.DataSet == withheld).Subject;
            section.Records.Should().BeEmpty();
            section.WithheldReason.Should().NotBeNullOrWhiteSpace();
        }

        // No other member's identifier anywhere, and nothing the safety team holds.
        var values = sections.AllValues();
        values.Should().NotContain(world.Other.Id.ToString());
        values.Should().NotContain(world.Other.Id.ToString("D"));
        values.Should().NotContain(world.Third.Id.ToString());
        sections.AllKeys().Should().NotContain(["reporterId", "resolvedBy", "resolutionNote", "recipientId", "authorId"]);

        (await Factory.ExportAccountAsync(world.Member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// The erasure tells Trust, Guides and Creator what went, through the outbox; once it is delivered,
    /// and once the account is erased, nothing writes the member back: not those consumers, and not a
    /// registration event delivered again, which would refresh the directory's copy of their name.
    /// </summary>
    [Fact]
    public async Task The_erasure_announces_what_went_and_nothing_delivered_afterwards_names_the_member()
    {
        var member = await MemberAsync();
        var other = await MemberAsync();
        var kept = await MemberAsync();

        var theirs = await PostAsync(member.Client, "Road closed by the market.");
        var others = await PostAsync(other.Client, "Is the market open?");
        var comment = await CommentAsync(member.Client, others, "It reopens at noon.");

        (await member.Client.PostAsJsonAsync($"{Root}/bookmarks",
            new { contentType = "post", contentId = others.Value }, JsonOptions)).EnsureSuccessStatusCode();
        (await member.Client.PostAsJsonAsync($"{Root}/follows/{other.Id}",
            new { targetType = "member" }, JsonOptions)).EnsureSuccessStatusCode();

        await Factory.DrainOutboxAsync();

        await Factory.EraseModuleAsync(Module, member.Id);

        var pending = await Factory.PendingOutboxAsync(limit: 500);

        pending.Should().Contain(message => message.EventType == typeof(CommunityPostRemovedIntegrationEvent).FullName
            && message.Payload.Contains(theirs.Value.ToString(), StringComparison.OrdinalIgnoreCase),
            "Trust takes back what the post earned, as it does when an author deletes one");
        pending.Should().Contain(message => message.EventType == typeof(CommunityCommentRemovedIntegrationEvent).FullName
            && message.Payload.Contains(comment.Value.ToString(), StringComparison.OrdinalIgnoreCase));
        pending.Should().Contain(message => message.EventType == typeof(CommunityBookmarkRemovedIntegrationEvent).FullName
            && message.Payload.Contains(member.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        pending.Should().Contain(message => message.EventType == typeof(CommunityFollowRemovedIntegrationEvent).FullName
            && message.Payload.Contains(member.Id.ToString(), StringComparison.OrdinalIgnoreCase));

        await Factory.EraseAccountAsync(member.Id);
        await Factory.DrainOutboxAsync();

        var held = await HeldAboutAsync(member.Id);

        // The member who stays has their directory row's name changed under them, so the same event has
        // something to write for them.
        await RenameInDirectoryAsync(kept.Id, "Somebody else");

        await Factory.PublishFactsAsync(Registered(member.Id), Registered(kept.Id));
        await Factory.DrainOutboxAsync();

        (await DirectoryNameAsync(kept.Id)).Should().Be("Amara Okafor", "a registration delivered again refreshes a member who is here");
        (await DirectoryNameAsync(member.Id)).Should().Be("Deleted member", "but never one who has gone");
        (await HeldAboutAsync(member.Id)).Should().Be(held, "nothing delivered afterwards wrote about them");
        held.Should().Be(new Held(0, 0, 0, 0, 0, 0, 0));
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    private sealed record Member(Guid Id, HttpClient Client);

    private sealed record World(
        Member Member,
        Member Other,
        Member Third,
        CommunityPostId PollPost,
        CommunityPostId Draft,
        CommunityPostId DeletedPost,
        CommunityPostId HiddenPost,
        CommunityPostId OrganisationPost,
        CommunityPostId OthersPost,
        CommentId OthersCommentOnPurged,
        CommentId UnansweredComment,
        CommentId AnsweredComment,
        CommentId ReplyToAnswered,
        VisibilityRuleId RuleInUse,
        Guid Photo,
        Held ThirdHeld);

    /// <summary>
    /// A member with something in every data set, through the route that writes it where there is
    /// one; another member whose post they engaged with and who engaged with theirs; a third who
    /// reported their post and engaged only with the other member's, which stays.
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var member = await MemberAsync();
        var other = await MemberAsync();
        var third = await MemberAsync();

        // The member's own posts: one with a poll, a draft, one they deleted, one hidden for review.
        var photo = await UploadAsync(member.Client);
        var pollPost = await PostAsync(member.Client, "Who is going to the town hall?",
            poll: new { question = "Going?", options = new[] { new { label = "Yes" }, new { label = "No" } } },
            attachments: new[] { new { kind = "image", mediaId = photo } });
        var draft = await PostAsync(member.Client, "Half a thought.", publish: false);
        var deleted = await PostAsync(member.Client, "Posted in the wrong place.");
        (await member.Client.DeleteAsync($"{Root}/posts/{deleted.Value}")).EnsureSuccessStatusCode();
        var hidden = await PostAsync(member.Client, "Something somebody reported.");

        await WithContextAsync(async db =>
        {
            var post = await db.Set<CommunityPost>().SingleAsync(row => row.Id == hidden);
            post.HidePendingReview().IsSuccess.Should().BeTrue();
        });

        var organisationPost = await SeedOrganisationPostAsync(member.Id);

        // The other member's post, with a poll the member votes on and a mention of the member.
        var othersPost = await PostAsync(other.Client, "Does anyone know if the market is open?",
            poll: new { question = "Open today?", options = new[] { new { label = "Yes" }, new { label = "No" } } });

        await WithContextAsync(async db =>
        {
            var post = await db.Set<CommunityPost>().SingleAsync(row => row.Id == othersPost);
            post.AddMention(MentionTarget.Resolved(MentionTargetType.Member, "amara", member.Id, "Amara Okafor"), 0, 6)
                .IsSuccess.Should().BeTrue();
        });

        // The thread on the member's purged post: another member comments, reacts, saves, shares, votes.
        var othersComment = await CommentAsync(other.Client, pollPost, "I'll be there.");
        await ReactAsync(other.Client, pollPost, "like");
        (await other.Client.PostAsJsonAsync($"{Root}/bookmarks",
            new { contentType = "post", contentId = pollPost.Value }, JsonOptions)).EnsureSuccessStatusCode();
        (await other.Client.PostAsJsonAsync($"{Root}/posts/{pollPost.Value}/shares",
            new { kind = "external", destination = "sms" }, JsonOptions)).EnsureSuccessStatusCode();
        await VoteAsync(other.Client, pollPost, "Yes");
        await ReportAsync(third.Client, pollPost, "Not a real event.");
        await ReactAsync(third.Client, othersPost, "like");
        (await third.Client.PostAsJsonAsync($"{Root}/bookmarks",
            new { contentType = "post", contentId = othersPost.Value }, JsonOptions)).EnsureSuccessStatusCode();
        (await third.Client.PostAsJsonAsync($"{Root}/follows/{other.Id}",
            new { targetType = "member" }, JsonOptions)).EnsureSuccessStatusCode();

        // The member's own comment on their purged post, and two on the other member's post: one
        // nobody answers and one somebody does.
        await CommentAsync(member.Client, pollPost, "See you all there.");
        var unanswered = await CommentAsync(member.Client, othersPost, "Probably closed.");
        var answered = await CommentAsync(member.Client, othersPost, "Meet at the bridge, @kofi.");
        var reply = await ReplyAsync(other.Client, answered, "Which bridge?");

        // What the member did to the other member's post.
        await ReactAsync(member.Client, othersPost, "like");
        await ReactAsync(member.Client, othersPost, "confirmed");
        (await member.Client.PostAsJsonAsync($"{Root}/posts/{othersPost.Value}/shares",
            new { kind = "external", destination = "whatsapp" }, JsonOptions)).EnsureSuccessStatusCode();

        var folder = await ReadIdAsync(await member.Client.PostAsJsonAsync($"{Root}/bookmarks/folders",
            new { name = "Later" }, JsonOptions), "folderId");
        (await member.Client.PostAsJsonAsync($"{Root}/bookmarks",
            new { contentType = "post", contentId = othersPost.Value, folderId = folder, note = "Check" }, JsonOptions))
            .EnsureSuccessStatusCode();

        (await member.Client.PostAsJsonAsync($"{Root}/follows/{other.Id}",
            new { targetType = "member" }, JsonOptions)).EnsureSuccessStatusCode();

        await VoteAsync(member.Client, othersPost, "Yes");
        await ReportAsync(member.Client, othersPost, "Out of date.");

        // A feed and two audience rules — no route writes either — one of them used by a post that stays.
        var ruleInUse = await SeedRulesAndFeedAsync(member.Id, other.Id);

        await Factory.DrainOutboxAsync();

        return new World(
            member, other, third, pollPost, draft, deleted, hidden, organisationPost, othersPost,
            othersComment, unanswered, answered, reply, ruleInUse, photo, await HeldAboutAsync(third.Id));
    }

    private async Task<Member> MemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Member(auth.User.Id, client);
    }

    private static async Task<CommunityPostId> PostAsync(
        HttpClient client, string body, bool publish = true, object? poll = null, object? attachments = null) =>
        CommunityPostId.From(await ReadIdAsync(await client.PostAsJsonAsync($"{Root}/posts",
            new { body, category = "Traffic", urgency = "Normal", publish, poll, attachments }, JsonOptions), "postId"));

    private static async Task<Guid> UploadAsync(HttpClient client)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");
        form.Add(new StringContent("image"), "kind");

        var response = await client.PostAsync("/api/v1/media/uploads/direct", form);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, body);

        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");

        return (data.TryGetProperty("mediaId", out var mediaId) ? mediaId : data.GetProperty("id")).GetGuid();
    }

    private static async Task<CommentId> CommentAsync(HttpClient client, CommunityPostId post, string body) =>
        CommentId.From(await ReadIdAsync(await client.PostAsJsonAsync(
            $"{Root}/posts/{post.Value}/comments", new { body }, JsonOptions), "commentId"));

    private static async Task<CommentId> ReplyAsync(HttpClient client, CommentId parent, string body) =>
        CommentId.From(await ReadIdAsync(await client.PostAsJsonAsync(
            $"{Root}/comments/{parent.Value}/replies", new { body }, JsonOptions), "commentId"));

    private static async Task ReactAsync(HttpClient client, CommunityPostId post, string reactionKey)
    {
        var response = await client.PostAsJsonAsync($"{Root}/posts/{post.Value}/reactions", new { reactionKey }, JsonOptions);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private async Task VoteAsync(HttpClient client, CommunityPostId post, string label)
    {
        var option = await Factory.ReadAsync(db => db.Set<CommunityPost>().AsNoTracking()
            .Where(row => row.Id == post)
            .Select(row => row.Poll!)
            .SingleAsync());

        var response = await client.PostAsJsonAsync($"{Root}/posts/{post.Value}/poll/votes",
            new { optionIds = new[] { option.Options.Single(candidate => candidate.Label == label).Id.Value } }, JsonOptions);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private static async Task ReportAsync(HttpClient client, CommunityPostId post, string description)
    {
        var response = await client.PostAsJsonAsync($"{Root}/reports", new
        {
            contentType = "post",
            contentId = post.Value,
            reason = "spam",
            description,
            evidenceUrl = "https://example.test/evidence"
        }, JsonOptions);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    /// <summary>A decision on record. What it does to the post is the moderation route's business, not this test's.</summary>
    private Task DecideAsync(
        Guid authorId, CommunityPostId post, ModerationActionType action, Guid moderatorId, string reason) =>
        WithContextAsync(db =>
        {
            db.Add(ModerationDecision.Record(
                ContentReference.Create(CommunityContentType.Post, post.Value),
                action,
                ModerationSource.Staff,
                moderatorId,
                reason,
                "Published",
                "Published",
                DateTimeOffset.UtcNow,
                contentAuthorId: authorId));

            return Task.CompletedTask;
        });

    /// <summary>A post published for an organisation. The route checks a membership Community does not hold.</summary>
    private async Task<CommunityPostId> SeedOrganisationPostAsync(Guid memberId)
    {
        CommunityPostId id = null!;

        await WithContextAsync(db =>
        {
            var post = CommunityPost.Draft(
                UserId.From(memberId),
                PublishingIdentity.ForOrganization(PublishingIdentityType.Organization, Guid.NewGuid(), "Lagos Mutual Aid"),
                PostBody.Create("Food bank open on Saturday.").Value,
                null,
                PostCategory.Traffic,
                UrgencyLevel.Normal,
                ContentAudience.Public,
                PostLocationContext.None,
                DateTimeOffset.UtcNow).Value;

            post.Publish(DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            db.Set<CommunityPost>().Add(post);
            id = post.Id;

            return Task.CompletedTask;
        });

        return id;
    }

    private async Task<VisibilityRuleId> SeedRulesAndFeedAsync(Guid memberId, Guid otherId)
    {
        VisibilityRuleId inUse = null!;

        await WithContextAsync(db =>
        {
            var member = UserId.From(memberId);

            var shared = VisibilityRule.Create(member, "Neighbours", VisibilityLevel.Members);
            shared.SetShared(true);
            shared.AddClause("country", "NG");

            var unused = VisibilityRule.Create(member, "Family", VisibilityLevel.Followers);

            db.Set<VisibilityRule>().AddRange(shared, unused);
            db.Set<FeedSubscription>().Add(FeedSubscription.Create(member, "home", DateTimeOffset.UtcNow, "Mine"));

            var post = CommunityPost.Draft(
                UserId.From(otherId),
                PublishingIdentity.Personal(),
                PostBody.Create("For the neighbours only.").Value,
                null,
                PostCategory.Traffic,
                UrgencyLevel.Normal,
                ContentAudience.ForRule(shared.Id),
                PostLocationContext.None,
                DateTimeOffset.UtcNow).Value;

            post.Publish(DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            db.Set<CommunityPost>().Add(post);

            inUse = shared.Id;

            return Task.CompletedTask;
        });

        return inUse;
    }

    private async Task RenameInDirectoryAsync(Guid userId, string name) =>
        await WithContextAsync(async db =>
        {
            var row = await db.Set<CommunityMember>().SingleAsync(candidate => candidate.UserId == UserId.From(userId));
            row.Refresh(name, "CA");
        });

    private Task<string> DirectoryNameAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<CommunityMember>().AsNoTracking()
            .Where(row => row.UserId == UserId.From(userId))
            .Select(row => row.DisplayName)
            .SingleAsync());

    private static UserRegisteredIntegrationEvent Registered(Guid userId) => new()
    {
        UserId = userId,
        FullName = "Amara Okafor",
        Nationality = "NG",
        CountryOfResidence = "CA",
        PreferredLanguage = "en"
    };

    /// <summary>Runs a change against a fresh context and saves it through the unit of work.</summary>
    private async Task WithContextAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response, string property)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").GetProperty(property).GetGuid();
    }

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private sealed record Counters(int Comments, int Reactions, int Shares, int Bookmarks);

    private Task<Counters> PostCountersAsync(CommunityPostId id) =>
        Factory.ReadAsync(async db =>
        {
            var post = await db.Set<CommunityPost>().IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id);

            return new Counters(
                post.Counters.CommentCount, post.Counters.ReactionCount, post.Counters.ShareCount, post.Counters.BookmarkCount);
        });

    private sealed record Held(
        int Reactions, int Shares, int Bookmarks, int Folders, int Follows, int Feeds, int MentionsMade);

    /// <summary>What the module holds of one member's that the erasure deletes, read by owner.</summary>
    private Task<Held> HeldAboutAsync(Guid userId) =>
        Factory.ReadAsync(async db =>
        {
            var member = UserId.From(userId);

            return new Held(
                await db.Set<Reaction>().CountAsync(row => row.UserId == member && row.ReactionKey != "confirmed"),
                await db.Set<Share>().CountAsync(row => row.SharedBy == member),
                await db.Set<CommunityBookmark>().CountAsync(row => row.UserId == member),
                await db.Set<BookmarkFolder>().CountAsync(row => row.OwnerId == member),
                await db.Set<Follow>().CountAsync(row => row.FollowerId == member),
                await db.Set<FeedSubscription>().CountAsync(row => row.UserId == member),
                await db.Set<Mention>().CountAsync(row => row.MentionedBy == member));
        });

    /// <summary>The identifiers of every comment the thread route returns, at any depth.</summary>
    private static async Task<IReadOnlyList<Guid>> ThreadAsync(HttpClient client, CommunityPostId post)
    {
        var response = await client.GetAsync($"{Root}/posts/{post.Value}/comments");
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        var ids = new List<Guid>();
        Collect(document.RootElement.GetProperty("data"), ids);

        return ids;

        static void Collect(JsonElement element, List<Guid> ids)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.NameEquals("commentId") && property.Value.TryGetGuid(out var id))
                        {
                            ids.Add(id);
                        }

                        Collect(property.Value, ids);
                    }

                    break;

                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Collect(item, ids);
                    }

                    break;
            }
        }
    }
}
