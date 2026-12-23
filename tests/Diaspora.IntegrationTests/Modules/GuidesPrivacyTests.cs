using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Guides.Domain.Analytics;
using Diaspora.Modules.Guides.Domain.Authors;
using Diaspora.Modules.Guides.Domain.Drafts;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Guides.Domain.Sections;
using Diaspora.Modules.Guides.Domain.Suggestions;
using Diaspora.Modules.Guides.Domain.ValueObjects;
using Diaspora.Modules.Guides.Domain.Versions;
using Diaspora.Modules.Guides.Domain.Votes;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Guides — 21 Dec 2026, PR 4a.
/// <para>
/// A guide the member wrote alone goes for good — archived and deleted first, so Trust and the
/// recommendations hear of it — with its versions, analytics and drafts, and every member's
/// suggestions and votes on it (Q5). A guide another member built on stays, without what a reviewer wrote
/// about it, and one under review is held. Their suggestions elsewhere stay, a pending one withdrawn; their
/// helpful votes go and the counts come down; their author standing goes and a Trust fact delivered
/// afterwards does not bring it back.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class GuidesPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Guides";
    private const string Root = "/api/v1/guides";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly string[] KeptDataSets =
    [
        "guides other members contributed to",
        "guides under review",
        "suggestions you made",
        "moderation notes you wrote",
    ];

    public GuidesPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_removes_the_guides_written_alone_and_keeps_what_others_built_on()
    {
        var world = await SeedAsync();
        var member = UserId.From(world.Member.Id);

        var drafts = await Factory.ReadAsync(db => db.Set<GuideDraftSnapshot>().CountAsync(row => row.SavedBy == member));
        drafts.Should().BeGreaterThan(0, "the member saved a draft");

        var sections = await Factory.OwnedRowsAsync<GuideSection>();
        var others = await OtherGuideAsync(world.OthersGuide);

        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, world.Member.Id);

        preview.Outcome("guides").Should().Be((ErasureOutcome.Deleted, 3), "the published one, the draft and the deleted one");
        preview.Outcome("guides other members contributed to").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("checks without a badge on guides that stay").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("guides under review").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("guide versions").Should().Be((ErasureOutcome.Deleted, 2), "one each for the two that were published");
        preview.Outcome("guide drafts").Should().Be((ErasureOutcome.Deleted, drafts));
        preview.Outcome("suggestions you made").Should().Be((ErasureOutcome.Retained, 2));
        preview.Outcome("helpful votes").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("author standing and badges").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("moderation notes you wrote").Should().Be((ErasureOutcome.Retained, 1));

        var erased = await Factory.EraseModuleAsync(Module, world.Member.Id);
        preview.ShouldMatchErasure(erased);

        // Gone, even past the soft-delete filter, with everything they owned and everything hanging off them.
        (await Factory.ReadAsync(db => db.Set<Guide>().IgnoreQueryFilters()
                .Where(guide => guide.AuthorId == member)
                .Select(guide => guide.Id)
                .ToListAsync()))
            .Should().BeEquivalentTo([world.BuiltOn, world.UnderReview]);

        (await MarkAsync(world.BuiltOn)).Should().Be(GuideTrustMark.None, "what the reviewer wrote was for the author");

        (await Factory.OwnedRowsAsync<GuideSection>()).Should().Be(sections - 3, "one section each, by cascade");
        (await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters()
                .CountAsync(asset => asset.Id == MediaId.From(world.Photo))))
            .Should().Be(0, "the guide's cover was erased before the guide went: its file and its row");

        var gone = new[] { world.WrittenAlone, world.Draft, world.Deleted };

        (await Factory.ReadAsync(db => db.Set<GuideVersion>().CountAsync(version => gone.Contains(version.GuideId))))
            .Should().Be(0, "versions have no foreign key and go by name");
        (await Factory.ReadAsync(db => db.Set<GuideAnalytics>().CountAsync(row => gone.Contains(row.GuideId))))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<GuideDraftSnapshot>().CountAsync(row => row.SavedBy == member)))
            .Should().Be(0);

        // Q5: another member's suggestion and vote on the purged guide went with it.
        (await Factory.ReadAsync(db => db.Set<GuideSuggestion>().CountAsync(row => row.GuideId == world.WrittenAlone)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<GuideVote>().CountAsync(row => row.GuideId == world.WrittenAlone)))
            .Should().Be(0);

        // The other member's guide: the vote came off both counts; the suggestions stay, the pending one withdrawn.
        var after = await OtherGuideAsync(world.OthersGuide);
        after.Helpful.Should().Be(others.Helpful - 1);
        after.AnalyticsHelpful.Should().Be(others.AnalyticsHelpful - 1, "the analytics row moves with the rollup");
        (await Factory.ReadAsync(db => db.Set<GuideVote>().CountAsync(row => row.VoterId == member))).Should().Be(0);

        (await Factory.ReadAsync(db => db.Set<GuideSuggestion>().AsNoTracking()
                .Where(row => row.AuthorId == member)
                .Select(row => row.Status)
                .ToListAsync()))
            .Should().BeEquivalentTo([GuideSuggestionStatus.Accepted, GuideSuggestionStatus.Withdrawn]);

        (await Factory.ReadAsync(db => db.Set<GuideAuthorStanding>().CountAsync(row => row.UserId == member)))
            .Should().Be(0);

        // Other members keep what is theirs: the suggestion that built on the member's guide, and their guide.
        (await Factory.ReadAsync(db => db.Set<GuideSuggestion>().AsNoTracking()
                .Where(row => row.AuthorId == UserId.From(world.Suggester.Id))
                .Select(row => new { row.GuideId, row.Status })
                .ToListAsync()))
            .Should().ContainSingle().Which.Should().Be(new { GuideId = world.BuiltOn, Status = GuideSuggestionStatus.Accepted },
                "the one on the purged guide went with it (Q5); the accepted one is part of a guide that stays");
        (await Factory.ReadAsync(db => db.Set<Guide>().CountAsync(guide => guide.Id == world.OthersGuide)))
            .Should().Be(1);

        (await Factory.ReadAsync(db => db.Set<Guide>().AsNoTracking().SingleAsync(guide => guide.Id == world.OthersGuide)))
            .ModerationNotes.Should().ContainSingle(note => note.AuthorId == member, "a note written as staff stays");

        // Trust and the recommendations hear of what went, as they do of an author's own archive and delete.
        var pending = await Factory.PendingOutboxAsync(limit: 500);
        pending.Should().Contain(message => message.EventType == typeof(GuideArchivedIntegrationEvent).FullName
            && message.Payload.Contains(world.WrittenAlone.Value.ToString(), StringComparison.OrdinalIgnoreCase));

        foreach (var guide in new[] { world.WrittenAlone, world.Draft })
        {
            pending.Should().Contain(message => message.EventType == typeof(GuideDeletedIntegrationEvent).FullName
                && message.Payload.Contains(guide.Value.ToString(), StringComparison.OrdinalIgnoreCase));
        }

        pending.Should().NotContain(message => message.EventType == typeof(GuideDeletedIntegrationEvent).FullName
            && message.Payload.Contains(world.Deleted.Value.ToString(), StringComparison.OrdinalIgnoreCase),
            "a guide the member deleted earlier was announced then");

        (await Factory.PreviewAccountErasureAsync(world.Member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);
    }

    [Fact]
    public async Task A_second_erasure_reports_only_what_stays_and_a_member_who_held_nothing_reports_nothing()
    {
        var world = await SeedAsync();

        var first = await Factory.EraseModuleAsync(Module, world.Member.Id);
        var again = await Factory.EraseModuleAsync(Module, world.Member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
        again.Where(result => KeptDataSets.Contains(result.DataSet)).Should().Equal(
            first.Where(result => KeptDataSets.Contains(result.DataSet)),
            "what stays is still held, and reported the same on every run");

        var (_, auth) = await RegisterAndVerifyAsync();
        (await Factory.EraseModuleAsync(Module, auth.User.Id)).ShouldHoldNothing();
    }

    [Fact]
    public async Task Export_gives_back_guides_versions_drafts_suggestions_votes_and_standing_and_withholds_moderation()
    {
        var world = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        var guides = sections.Records("guides");
        guides.Should().HaveCount(5, "every guide they wrote, the deleted one included");
        guides.Should().Contain(guide => (string?)guide["title"] == "Renewing a passport abroad"
            && guide["sections"] is List<Dictionary<string, object?>>);
        guides.Should().ContainSingle(guide => guide["verificationReason"] != null, "one was checked and turned down")
            .Which.Should().Contain("title", "Opening a bank account")
            .And.Contain("verificationReason", CopiedText)
            .And.Contain("verification", "None");

        sections.Records("guide versions").Should().HaveCount(4).And.OnlyContain(version => version["snapshot"] is string);
        sections.Records("guide drafts").Should().NotBeEmpty();
        sections.Records("suggestions you made").Should().HaveCount(2)
            .And.Contain(suggestion => (string?)suggestion["proposedText"] == "Add the embassy's opening hours.");
        sections.Records("helpful votes").Should().ContainSingle().Which["vote"].Should().Be("Helpful");

        var standing = sections.Records("author standing and badges").Should().ContainSingle().Subject;
        standing.Keys.Should().Contain(["approvedContributor", "communityGuide", "trustLevel", "badges"]);
        standing["trustLevel"].Should().NotBeNull("Trust's level for them, whatever Trust last said");
        standing["badges"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().Contain(badge => (string?)badge["badge"] == "Guide author" && (string?)badge["countryCode"] == "NG",
                "every badge, Trust's own awards beside the one seeded here");

        foreach (var withheld in new[] { "moderation notes on your guides", "moderation state and flags on your guides" })
        {
            var section = sections.Should().ContainSingle(candidate => candidate.DataSet == withheld).Subject;
            section.Records.Should().BeEmpty();
            section.WithheldReason.Should().NotBeNullOrWhiteSpace();
        }

        sections.AllKeys().Should().NotContain(["moderationState", "moderationNotes", "authorId", "voterId", "decidedBy"]);

        var values = sections.AllValues();
        foreach (var other in new[] { world.Other.Id, world.Suggester.Id, world.Voter.Id })
        {
            values.Should().NotContain(value => value.Contains(other.ToString(), StringComparison.OrdinalIgnoreCase));
        }

        (await Factory.ExportAccountAsync(world.Member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// The standing is a copy of Trust's facts. Once the member is erased, a Trust fact about them
    /// delivered afterwards does not get-or-create it back; the same fact about a member who is here does.
    /// </summary>
    [Fact]
    public async Task A_trust_fact_delivered_after_the_erasure_does_not_bring_the_standing_back()
    {
        var (_, erasedAuth) = await RegisterAndVerifyAsync();
        var (_, keptAuth) = await RegisterAndVerifyAsync();

        var erased = erasedAuth.User.Id;
        var kept = keptAuth.User.Id;

        await SeedStandingAsync(erased);

        await Factory.EraseModuleAsync(Module, erased);
        await Factory.EraseAccountAsync(erased);
        await Factory.DrainOutboxAsync();

        foreach (var userId in new[] { erased, kept })
        {
            await Factory.PublishFactsAsync(
                new BadgeAwardedIntegrationEvent { UserId = userId, Badge = "Helper", AwardedAt = DateTimeOffset.UtcNow },
                new TrustLevelChangedIntegrationEvent
                {
                    UserId = userId,
                    PreviousLevel = "Basic",
                    CurrentLevel = "Trusted",
                    PlatformTrustLevel = "Verified",
                    Reason = "Steady contributions",
                    ChangedAt = DateTimeOffset.UtcNow
                });
        }

        await Factory.DrainOutboxAsync();

        (await StandingsAsync(kept)).Should().Be(1, "a member who is here gets a standing from Trust's facts");
        (await StandingsAsync(erased)).Should().Be(0, "but never one who has gone");
    }

    /// <summary>
    /// A guide that outlives its author keeps the badge it was granted: it is about the guide, and Trust finds the
    /// guide by it to take it back. When Trust does, the badge goes, and nobody is left to read why.
    /// </summary>
    [Fact]
    public async Task A_badge_outlives_the_author_and_a_later_decision_writes_nothing_about_them()
    {
        var (gone, here, suggester) = (await MemberAsync(), await MemberAsync(), await MemberAsync());
        var (ofPending, ofBadge, ofOther) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var pending = await BuiltOnAsync(gone, suggester, "Finding a school", ofPending);
        var badged = await BuiltOnAsync(gone, suggester, "Paying tax in two countries", ofBadge);
        var others = await BuiltOnAsync(here, suggester, "Choosing a doctor", ofOther);

        foreach (var (guide, verification) in new[] { (badged, ofBadge), (others, ofOther) })
        {
            await DecideCheckAsync(guide, verification, GuideVerificationState.Verified, "expert-reviewed", reason: null);
        }

        var preview = await Factory.PreviewModuleAsync(Module, gone.Id);
        preview.Outcome("guides other members contributed to").Should().Be((ErasureOutcome.Retained, 2));
        preview.Outcome("checks without a badge on guides that stay")
            .Should().Be((ErasureOutcome.Deleted, 1), "nobody will answer the one still open");

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, gone.Id));
        await Factory.EraseAccountAsync(gone.Id);

        (await MarkAsync(pending)).Should().Be(GuideTrustMark.None);
        (await MarkAsync(badged)).Should().Match<GuideTrustMark>(mark =>
            mark.State == GuideVerificationState.Verified && mark.VerificationId == ofBadge);

        // Decided while the account was going, and delivered once it had gone.
        await Factory.PublishFactsAsync(
            new VerificationApprovedIntegrationEvent
            {
                VerificationId = ofPending,
                UserId = gone.Id,
                VerificationType = "CommunityGuide",
                Partial = false,
                ApprovedAt = DateTimeOffset.UtcNow
            },
            Withdrawn(ofBadge, gone),
            Withdrawn(ofOther, here));
        await Factory.DrainOutboxAsync();

        (await MarkAsync(pending)).Should().Be(GuideTrustMark.None);
        (await MarkAsync(badged)).Should().Match<GuideTrustMark>(mark =>
            mark.State == GuideVerificationState.Revoked && mark.Badge == null && mark.Reason == null);
        (await MarkAsync(others)).Reason.Should().Be(CopiedText, "an author who is here is told why");

        static VerificationRevokedIntegrationEvent Withdrawn(Guid verification, Member author) => new()
        {
            VerificationId = verification,
            UserId = author.Id,
            VerificationType = "CommunityGuide",
            Reason = CopiedText,
            RevokedAt = DateTimeOffset.UtcNow
        };
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    /// <summary>What a reviewer wrote to an author, and about them.</summary>
    private const string CopiedText = "The author copied this from somebody else's page.";

    private sealed record Member(Guid Id, HttpClient Client);

    private sealed record World(
        Member Member,
        Member Other,
        Member Suggester,
        Member Voter,
        GuideId WrittenAlone,
        GuideId BuiltOn,
        GuideId Draft,
        GuideId UnderReview,
        GuideId Deleted,
        GuideId OthersGuide,
        Guid Photo);

    private sealed record OtherCounts(int Helpful, int? AnalyticsHelpful);

    /// <summary>
    /// A member with a guide written alone (with another member's pending suggestion and vote on it,
    /// and a draft saved), one another member built on whose check was refused, a draft never published,
    /// one hidden for review and one they deleted; their vote and two suggestions — one accepted, one
    /// pending — on another member's guide, a moderation note they wrote on it as staff, and an author
    /// standing.
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var member = await MemberAsync();
        var other = await MemberAsync();
        var suggester = await MemberAsync();
        var voter = await MemberAsync();

        var alone = await GuideAsync(member.Client, "Renewing a passport abroad");
        var photo = await UploadAsync(member.Client);
        await DataAsync(await member.Client.PostAsJsonAsync($"{Root}/{alone.Value}/media",
            new { mediaId = photo, role = "Cover" }, JsonOptions));
        (await member.Client.PutAsJsonAsync($"{Root}/{alone.Value}/draft",
            new { sections = Sections("A better way, maybe.") }, JsonOptions)).EnsureSuccessStatusCode();
        await SuggestAsync(suggester.Client, alone, "Mention the photo rules.");
        await VoteAsync(voter.Client, alone);

        var refused = Guid.NewGuid();
        var builtOn = await BuiltOnAsync(member, suggester, "Opening a bank account", refused);
        await DecideCheckAsync(builtOn, refused, GuideVerificationState.None, badge: null, CopiedText);

        var draft = await GuideAsync(member.Client, "Half a guide", publish: false);
        var underReview = await GuideAsync(member.Client, "Something somebody reported");

        await WithGuideAsync(underReview, guide =>
            guide.Hide("Reported for review.", null, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

        var deleted = await GuideAsync(member.Client, "A guide they took down");
        (await member.Client.DeleteAsync($"{Root}/{deleted.Value}")).EnsureSuccessStatusCode();

        var others = await GuideAsync(other.Client, "Getting a residence permit");
        await VoteAsync(member.Client, others);
        var theirs = await SuggestAsync(member.Client, others, "Add the embassy's opening hours.");
        await DecideAsync(other.Client, theirs);
        await SuggestAsync(member.Client, others, "Add a checklist.");

        await WithGuideAsync(others, guide =>
            guide.AddModerationNote(Guid.NewGuid(), UserId.From(member.Id), "Checked the sources.", DateTimeOffset.UtcNow)
                .IsSuccess.Should().BeTrue());

        await SeedStandingAsync(member.Id);
        await Factory.DrainOutboxAsync();

        return new World(member, other, suggester, voter, alone, builtOn, draft, underReview, deleted, others, photo);
    }

    private async Task<Member> MemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Member(auth.User.Id, client);
    }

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

    private static object[] Sections(string body) =>
    [
        new
        {
            sectionId = Guid.NewGuid(),
            title = "What to do",
            order = 0,
            blocks = new[] { new { blockId = Guid.NewGuid(), kind = "Markdown", order = 0, content = body } }
        }
    ];

    private static async Task<GuideId> GuideAsync(HttpClient client, string title, bool publish = true)
    {
        var created = await DataAsync(await client.PostAsJsonAsync(Root,
            new { title, categoryKey = "immigration", language = "en", countryCode = "NG" }, JsonOptions));
        var id = created.GetProperty("guideId").GetGuid();

        await DataAsync(await client.PutAsJsonAsync($"{Root}/{id}",
            new { title, countryCode = "NG", sections = Sections("Take the form, the fee and one hour of patience.") },
            JsonOptions));

        if (publish)
        {
            await DataAsync(await client.PostAsJsonAsync($"{Root}/{id}/publish",
                new { revisionNotes = "First edition." }, JsonOptions));
        }

        return GuideId.From(id);
    }

    /// <summary>A guide with another member's suggestion in it, and a check asked for that nobody has answered.</summary>
    private async Task<GuideId> BuiltOnAsync(Member author, Member suggester, string title, Guid verification)
    {
        var id = await GuideAsync(author.Client, title);
        await DecideAsync(author.Client, await SuggestAsync(suggester.Client, id, "Bring a utility bill."));

        await WithGuideAsync(id, guide =>
            guide.SubmitForVerification(DateTimeOffset.UtcNow, UserId.From(author.Id), verification)
                .IsSuccess.Should().BeTrue());

        return id;
    }

    private Task DecideCheckAsync(
        GuideId id, Guid verification, GuideVerificationState outcome, string? badge, string? reason) =>
        WithGuideAsync(id, guide =>
            guide.ApplyVerificationDecision(outcome, verification, badge, reason, DateTimeOffset.UtcNow)
                .IsSuccess.Should().BeTrue());

    private static async Task<Guid> SuggestAsync(HttpClient client, GuideId guide, string text) =>
        (await DataAsync(await client.PostAsJsonAsync($"{Root}/{guide.Value}/suggestions",
            new { proposedContent = text, rationale = "Readers ask." }, JsonOptions)))
        .GetProperty("suggestionId").GetGuid();

    private static async Task DecideAsync(HttpClient client, Guid suggestion) =>
        await DataAsync(await client.PostAsJsonAsync($"{Root}/suggestions/{suggestion}/decision",
            new { accept = true, note = "Thank you." }, JsonOptions));

    private static async Task VoteAsync(HttpClient client, GuideId guide) =>
        await DataAsync(await client.PostAsJsonAsync($"{Root}/{guide.Value}/vote", new { kind = "Helpful" }, JsonOptions));

    private async Task WithGuideAsync(GuideId id, Action<Guide> change)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        change(await db.Set<Guide>().SingleAsync(guide => guide.Id == id));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task SeedStandingAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var now = DateTimeOffset.UtcNow;

        var standing = GuideAuthorStanding.Create(GuideAuthorStandingId.New(), UserId.From(userId)).Value;
        standing.ApplyTrustLevel("Trusted", now);
        standing.AwardBadge("Guide author", "NG", now);

        db.Set<GuideAuthorStanding>().Add(standing);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private Task<OtherCounts> OtherGuideAsync(GuideId id) =>
        Factory.ReadAsync(async db =>
        {
            var guide = await db.Set<Guide>().AsNoTracking().SingleAsync(row => row.Id == id);
            var analytics = await db.Set<GuideAnalytics>().AsNoTracking().SingleOrDefaultAsync(row => row.GuideId == id);

            return new OtherCounts(guide.Engagement.HelpfulCount, analytics?.HelpfulVotes);
        });

    private Task<GuideTrustMark> MarkAsync(GuideId id) =>
        Factory.ReadAsync(async db =>
            (await db.Set<Guide>().IgnoreQueryFilters().AsNoTracking().SingleAsync(guide => guide.Id == id)).TrustMark);

    private Task<int> StandingsAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<GuideAuthorStanding>().CountAsync(row => row.UserId == UserId.From(userId)));

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
