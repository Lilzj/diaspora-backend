using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Moderation;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What an erasure keeps for staff, and what becomes of it when that time is up, in every module that keeps something
/// (23 Dec 2026).
/// <para>
/// One suite for all of them, because a member is told the same thing whichever it is: it goes when the review ends,
/// and what was reported about it goes twelve months later. What each module keeps meanwhile, and for whom, is in its
/// own suite. When the platform asks again is in <c>ErasureFollowUpTests</c>.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class KeptForAWhileTests : PooledIdentityTestBase
{
    private const string SafetyLine = "reports about what you published, and moderators' notes";

    /// <summary>One kind of thing that a member publishes and staff can take down.</summary>
    /// <param name="Module">As the module names itself in a receipt.</param>
    /// <param name="Schema">Where its tables are.</param>
    /// <param name="MakeAsync">
    /// Makes one for the first person, with some words in whatever is promised to go. The second is somebody else, for
    /// what it takes two people to make.
    /// </param>
    private sealed record Kind(
        string Module, string Schema, Func<ListingPerson, ListingPerson, string, Task<Guid>> MakeAsync);

    /// <summary>How something comes to be spoken of behind its owner's back.</summary>
    /// <param name="RelyOnAsync">Somebody else deals with it, so that it outlives its owner.</param>
    /// <param name="SpeakAsync">A report by that person, and a line written by staff, both in the same words.</param>
    /// <param name="Line">Where a receipt says what became of them.</param>
    /// <param name="Records">How many that makes.</param>
    private sealed record Talk(
        Func<ListingPerson, ListingPerson, Guid, Task> RelyOnAsync,
        Func<WebApplicationFactory<Api.Program>, ListingPerson, ListingPerson, Guid, string, Task> SpeakAsync,
        string Line = SafetyLine,
        int Records = 2);

    private static readonly Dictionary<string, Kind> Kinds = new(StringComparer.Ordinal)
    {
        [ModerationContentTypes.CommunityPost] = new(
            "Community", "community", (owner, _, words) => owner.PublishPostAsync(words)),
        [ModerationContentTypes.CommunityComment] = new(
            "Community", "community", (owner, other, words) => owner.PublishCommentAsync(other, words)),
        [ModerationContentTypes.Guide] = new(
            "Guides", "guides", (owner, _, words) => owner.PublishGuideAsync(words)),
        [ModerationContentTypes.MarketplaceListing] = new(
            "Marketplace", "marketplace", (owner, _, words) => owner.PublishListingAsync(words)),
        [ModerationContentTypes.HousingListing] = new(
            "Housing", "housing", (owner, _, words) => owner.PublishHomeAsync(words)),
        [ModerationContentTypes.Job] = new(
            "Jobs", "jobs", (owner, _, words) => owner.PublishJobAsync(words)),
        [ModerationContentTypes.Provider] = new(
            "Providers", "providers", (owner, _, words) => owner.PublishBusinessAsync(words)),
        [ModerationContentTypes.Event] = new(
            "CommunityLife", "community_life", (owner, _, words) => owner.PublishEventAsync(words)),
        [ModerationContentTypes.Organization] = new(
            "CommunityLife", "community_life", (owner, _, words) => owner.PublishOrganisationAsync(words)),
        [ModerationContentTypes.Media] = new(
            "Media", "media", (owner, _, words) => ListingsTestDriver.UploadAsync(owner, $"{words}.png")),
    };

    private static readonly Dictionary<string, Talk> Talks = new(StringComparer.Ordinal)
    {
        // A post goes at once, and what was decided and reported about it stays under its author's name.
        [ModerationContentTypes.CommunityPost] = new(NobodyAsync, SpeakOfPostAsync, "moderation of your content"),
        [ModerationContentTypes.Guide] = new(ImproveGuideAsync, SpeakOfGuideAsync, Records: 1),
        [ModerationContentTypes.MarketplaceListing] = new(
            (_, other, listing) => other.MakeOfferAsync(listing), SpeakOfListingAsync),
        [ModerationContentTypes.HousingListing] = new(
            (_, other, home) => other.AskToViewAsync(home), SpeakOfHomeAsync),
        [ModerationContentTypes.Job] = new(ApplyAsync, SpeakOfJobAsync),
        [ModerationContentTypes.Event] = new(NobodyAsync, SpeakOfEventAsync),
        [ModerationContentTypes.Organization] = new(NobodyAsync, SpeakOfOrganisationAsync),
    };

    public KeptForAWhileTests(CustomWebApplicationFactory factory) : base(factory) { }

    public static TheoryData<string> WhatStaffTakeDown => [.. Kinds.Keys];

    public static TheoryData<string> WhatPeopleReport => [.. Talks.Keys];

    /// <summary>
    /// Hidden when its owner goes, it stays for whoever has to decide, and is still there when the account is gone
    /// through again before they have. The first time after they have, whatever was promised to go goes. Somebody
    /// else's, hidden just the same, is not touched.
    /// </summary>
    [Theory]
    [MemberData(nameof(WhatStaffTakeDown))]
    public async Task What_staff_have_in_front_of_them_goes_with_the_first_run_after_they_have_decided(string contentType)
    {
        var kind = Kinds[contentType];
        var (gone, here, other) = (await PersonAsync(), await PersonAsync(), await PersonAsync());
        var (words, others) = (PublishedThingsTestDriver.UniqueWords(), PublishedThingsTestDriver.UniqueWords());
        var theirs = await kind.MakeAsync(gone, other, words);
        var neighbours = await kind.MakeAsync(here, other, others);

        foreach (var content in new[] { theirs, neighbours })
        {
            await HideAsync(contentType, content);
        }

        var review = await Factory.OpenReviewAsync(contentType, theirs, gone.Id);
        await Factory.OpenReviewAsync(contentType, neighbours, here.Id);
        await Factory.DrainOutboxAsync();
        var untouched = await SayingAsync(kind, others);

        (await Factory.EraseModuleAsync(kind.Module, gone.Id)).Should().Contain(result => WaitsForStaff(result));
        var waiting = await Factory.EraseModuleAgainAsync(kind.Module, gone.Id);

        waiting.Should().Contain(result => WaitsForStaff(result), "nobody has decided yet");
        (await SayingAsync(kind, words)).Should().NotBeEmpty("staff still need what they are looking at");

        await Factory.EndReviewAsync(review);
        var last = await Factory.EraseModuleAgainAsync(kind.Module, gone.Id);

        last.Should().NotContain(result => WaitsForStaff(result));
        (await SayingAsync(kind, words)).Should().BeEmpty("the review it was kept for is over");
        (await SayingAsync(kind, others)).Should().Equal(untouched, "nobody else's is any business of this account's");
    }

    /// <summary>
    /// What other people reported about their things and what moderators wrote is kept as long as somebody could
    /// complain, and the member is told so in one line that speaks for every module. A module that then went on
    /// keeping its own would make that line untrue.
    /// </summary>
    [Theory]
    [MemberData(nameof(WhatPeopleReport))]
    public async Task What_was_said_about_their_things_goes_when_nobody_can_complain_any_more(string contentType)
    {
        var (kind, talk) = (Kinds[contentType], Talks[contentType]);
        var (gone, here, other) = (await PersonAsync(), await PersonAsync(), await PersonAsync());
        var (about, aboutNeighbours) = (PublishedThingsTestDriver.UniqueWords(), PublishedThingsTestDriver.UniqueWords());

        foreach (var (owner, said) in new[] { (gone, about), (here, aboutNeighbours) })
        {
            var content = await kind.MakeAsync(owner, other, PublishedThingsTestDriver.UniqueWords());
            await talk.RelyOnAsync(owner, other, content);
            await talk.SpeakAsync(Factory, owner, other, content, said);
        }

        await Factory.DrainOutboxAsync();
        var (before, neighboursBefore) = (await SayingAsync(kind, about), await SayingAsync(kind, aboutNeighbours));
        before.Should().NotBeEmpty();

        await Factory.EraseModuleAsync(kind.Module, gone.Id);
        var early = await Factory.EraseModuleAgainAsync(kind.Module, gone.Id);

        early.Should().NotContain(
            result => result.DataSet == SafetyLine, "a line of this module's own would tell them there is something");
        (await SayingAsync(kind, about)).Should().Equal(before, "a complaint may still need it");
        var rows = await RowsAsync(kind);

        var last = await Factory.EraseModuleAgainAsync(kind.Module, gone.Id, complaintsPeriodOver: true);

        last.Outcome(talk.Line).Should().Be((ErasureOutcome.Deleted, talk.Records));
        (await SayingAsync(kind, about)).Should().BeEmpty();
        (await SayingAsync(kind, aboutNeighbours)).Should().Equal(neighboursBefore);
        (await RowsAsync(kind)).Should().Be(rows - talk.Records, "and nothing else goes with it");

        (await Factory.EraseModuleAgainAsync(kind.Module, gone.Id, complaintsPeriodOver: true))
            .Should().NotContain(result => result.Outcome == ErasureOutcome.Deleted, "it was all done the first time");
        (await RowsAsync(kind)).Should().Be(rows - talk.Records);
    }

    /// <summary>
    /// A case that is still open when the twelve months are over is not closed by a date. What was said about the thing
    /// stays as long as somebody has to decide about it, also where the thing itself would stay anyway.
    /// </summary>
    [Theory]
    [MemberData(nameof(WhatPeopleReport))]
    public async Task What_was_said_about_something_staff_still_have_to_decide_about_stays_until_they_have(string contentType)
    {
        var (kind, talk) = (Kinds[contentType], Talks[contentType]);
        var (gone, other) = (await PersonAsync(), await PersonAsync());
        var words = PublishedThingsTestDriver.UniqueWords();
        var content = await kind.MakeAsync(gone, other, PublishedThingsTestDriver.UniqueWords());
        await talk.RelyOnAsync(gone, other, content);
        await talk.SpeakAsync(Factory, gone, other, content, words);
        await HideAsync(contentType, content);
        var review = await Factory.OpenReviewAsync(contentType, content, gone.Id);
        await Factory.DrainOutboxAsync();
        var before = await SayingAsync(kind, words);
        before.Should().NotBeEmpty();

        await Factory.EraseModuleAsync(kind.Module, gone.Id);
        await Factory.EraseModuleAgainAsync(kind.Module, gone.Id, complaintsPeriodOver: true);

        (await SayingAsync(kind, words)).Should().Equal(before, "whoever decides has to read it");

        await Factory.EndReviewAsync(review);
        await Factory.EraseModuleAgainAsync(kind.Module, gone.Id, complaintsPeriodOver: true);

        (await SayingAsync(kind, words)).Should().BeEmpty("nobody needs it any more");
    }

    /// <summary>
    /// A new kind of content that staff can take down is one more that an erasure keeps for them, so it has to be in
    /// the list above. A fundraiser stays as it is for whoever gave to it, reviewed or not.
    /// </summary>
    [Fact]
    public void Everything_staff_can_take_down_is_asked_about()
    {
        using var scope = Factory.Services.CreateScope();

        scope.ServiceProvider.GetServices<IModerationTarget>().Select(target => target.ContentType)
            .Should().BeEquivalentTo([.. Kinds.Keys, ModerationContentTypes.Fundraiser]);
    }

    private static bool WaitsForStaff(ErasureResult result) => result.Until == ErasureRetentionEnd.ReviewEnds;

    // ── Who relies on it ─────────────────────────────────────────────────────────────────────

    private static Task NobodyAsync(ListingPerson owner, ListingPerson other, Guid content) => Task.CompletedTask;

    private static async Task ImproveGuideAsync(ListingPerson owner, ListingPerson other, Guid guide)
    {
        var suggestion = await other.MakeAsync(
            $"/api/v1/guides/{guide}/suggestions",
            new { proposedContent = "Bring a utility bill.", rationale = "Readers ask." }, "suggestionId");

        await owner.SendAsync(
            $"/api/v1/guides/suggestions/{suggestion}/decision", new { accept = true, note = "Thank you." });
    }

    private static Task ApplyAsync(ListingPerson owner, ListingPerson other, Guid job) =>
        other.SendAsync(
            $"/api/v1/jobs/{job}/apply",
            new { coverLetter = "I have eight years on acute wards.", attachments = Array.Empty<object>() });

    // ── What was said about it ───────────────────────────────────────────────────────────────

    private static async Task SpeakOfPostAsync(
        WebApplicationFactory<Api.Program> factory, ListingPerson owner, ListingPerson other, Guid post, string words)
    {
        await other.SendAsync(
            "/api/v1/community/reports",
            new { contentType = "post", contentId = post, reason = "spam", description = words });
        await factory.ChangeAsync(db => Task.FromResult(db.Add(ModerationDecision.Record(
            ContentReference.Create(CommunityContentType.Post, post),
            ModerationActionType.Approve,
            ModerationSource.Staff,
            Guid.NewGuid(),
            words,
            "Published",
            "Published",
            DateTimeOffset.UtcNow,
            contentAuthorId: owner.Id))));
    }

    /// <summary>Only a note: nobody can report a guide to the module itself.</summary>
    private static Task SpeakOfGuideAsync(
        WebApplicationFactory<Api.Program> factory, ListingPerson owner, ListingPerson other, Guid guide, string words) =>
        factory.ChangeAsync(async db =>
            (await db.Set<Guide>().SingleAsync(row => row.Id == GuideId.From(guide)))
            .AddModerationNote(Guid.NewGuid(), UserId.New(), words, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

    private static async Task SpeakOfListingAsync(
        WebApplicationFactory<Api.Program> factory, ListingPerson owner, ListingPerson other, Guid listing, string words)
    {
        await other.ReportItemAsync(listing, words);
        await factory.ChangeAsync(async db =>
            (await db.Set<MarketplaceListing>().SingleAsync(row => row.Id == MarketplaceListingId.From(listing)))
            .AddModerationNote(Guid.NewGuid(), UserId.New(), words, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
    }

    private static async Task SpeakOfHomeAsync(
        WebApplicationFactory<Api.Program> factory, ListingPerson owner, ListingPerson other, Guid home, string words)
    {
        await other.ReportHomeAsync(home, words);
        await factory.ChangeAsync(async db =>
            (await db.Set<HousingListing>().SingleAsync(row => row.Id == HousingListingId.From(home)))
            .AddModerationNote(Guid.NewGuid(), UserId.New(), words, DateTimeOffset.UtcNow));
    }

    private static async Task SpeakOfJobAsync(
        WebApplicationFactory<Api.Program> factory, ListingPerson owner, ListingPerson other, Guid job, string words)
    {
        await other.SendAsync($"/api/v1/jobs/postings/{job}/reports", new { reason = "FeeRequested", detail = words });
        await factory.ChangeAsync(async db =>
            (await db.Set<JobPosting>().SingleAsync(row => row.Id == JobPostingId.From(job)))
            .AddModerationNote(Guid.NewGuid(), UserId.New(), words, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
    }

    private static async Task SpeakOfEventAsync(
        WebApplicationFactory<Api.Program> factory, ListingPerson owner, ListingPerson other, Guid id, string words)
    {
        await other.SendAsync($"/api/v1/community-life/events/{id}/reports", new { reason = "Other", detail = words });
        await factory.ChangeAsync(async db =>
            (await db.Set<CommunityEvent>().SingleAsync(row => row.Id == CommunityEventId.From(id)))
            .AddModerationNote(Guid.NewGuid(), UserId.New(), words, DateTimeOffset.UtcNow));
    }

    private static async Task SpeakOfOrganisationAsync(
        WebApplicationFactory<Api.Program> factory, ListingPerson owner, ListingPerson other, Guid id, string words)
    {
        await other.SendAsync(
            $"/api/v1/community-life/organizations/{id}/reports", new { reason = "Other", detail = words });
        await factory.ChangeAsync(async db =>
            (await db.Set<Organization>().SingleAsync(row => row.Id == OrganizationId.From(id)))
            .AddModerationNote(Guid.NewGuid(), UserId.New(), words, DateTimeOffset.UtcNow));
    }

    // ── Plumbing ─────────────────────────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    /// <summary>As staff take something down while they look at it, whatever it is.</summary>
    private async Task HideAsync(string contentType, Guid content)
    {
        using var scope = Factory.Services.CreateScope();

        (await scope.ServiceProvider.GetServices<IModerationTarget>()
                .Single(target => target.ContentType == contentType)
                .ApplyAsync(
                    content,
                    ModerationOutcome.HidePendingReview,
                    new ModerationActor(
                        Guid.NewGuid(), Guid.NewGuid(), ModerationReasonCode.FraudOrScam, "Reported as a fraud.")))
            .IsSuccess.Should().BeTrue();

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>The module's own tables that have some words anywhere in them.</summary>
    private async Task<List<string>> SayingAsync(Kind kind, string words) =>
        await Factory.TablesHoldingAsync(words, kind.Schema);

    /// <summary>How many rows the module has, over all its tables.</summary>
    private Task<int> RowsAsync(Kind kind) =>
        Factory.ReadAsync(async db =>
        {
            var names = db.GetService<ISqlGenerationHelper>();
            var rows = 0;

            foreach (var table in db.Model.GetRelationalModel().Tables.Where(table => table.Schema == kind.Schema))
            {
                // The name is the model's, never input, so composing it into the text is safe.
                var sql = $"SELECT CAST(COUNT(*) AS INTEGER) AS \"Value\" FROM {names.DelimitIdentifier(table.Name, table.Schema)}";
                rows += await db.Database.SqlQueryRaw<int>(sql).SingleAsync();
            }

            return rows;
        });
}
