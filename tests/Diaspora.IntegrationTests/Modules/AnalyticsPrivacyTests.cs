using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Analytics.Application.Services;
using Diaspora.Modules.Analytics.Domain.Dimensions;
using Diaspora.Modules.Analytics.Domain.Enums;
using Diaspora.Modules.Analytics.Domain.Events;
using Diaspora.Platform.Operations.Privacy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Analytics' activity store — 21 Dec 2026, PR 4a.
/// <para>
/// Everything recorded about what the member did is stored under their actor key, and until now nothing
/// erased it: <c>DeleteForActorAsync</c> was named as the erasure path and never called. Now the rows
/// go; what other members did to the member's content stays, under its owner; the reporting copy of
/// the member's guides and personal posts goes; and a fact about the member delivered afterwards is
/// refused. The download gives back what they did — no key, no hash.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class AnalyticsPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Analytics";

    public AnalyticsPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_deletes_the_members_activity_and_the_reporting_copy_of_their_content_and_nothing_of_anyone_else()
    {
        var (member, other) = (await MemberAsync(), await MemberAsync());

        var guide = Guid.NewGuid();
        var personalPost = Guid.NewGuid();
        var organisationPost = Guid.NewGuid();

        await Factory.PublishFactsAsync(
            Saved(member, Guid.NewGuid(), other),
            Saved(member, Guid.NewGuid(), other),
            Saved(member, Guid.NewGuid(), other),
            Saved(other, guide, member),
            Saved(other, personalPost, member),
            GuidePublished(member, guide),
            PostPublished(member, personalPost, organisation: null),
            PostPublished(member, organisationPost, organisation: Guid.NewGuid()));
        await Factory.DrainOutboxAsync();

        (await ActivityAsync(member)).Should().Be(6, "three saves and three publications");
        (await ActivityAsync(other)).Should().Be(2);
        (await OthersOnAsync(member)).Should().Be(2, "the other member's saves of the member's content");

        var preview = await Factory.PreviewModuleAsync(Module, member);

        preview.Outcome("activity recorded").Should().Be((ErasureOutcome.Deleted, 6));
        preview.Outcome("details of your posts, guides and businesses kept for reporting").Should().Be((ErasureOutcome.Deleted, 2),
            "the guide and the personal post; the organisation's post keeps its row");
        preview.Outcome("saved analytics reports").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("analytics exports").Should().Be((ErasureOutcome.NothingHeld, 0));

        var erased = await Factory.EraseModuleAsync(Module, member);
        preview.ShouldMatchErasure(erased);

        (await ActivityAsync(member)).Should().Be(0, "every row under the member's actor key is gone");
        (await ActivityAsync(other)).Should().Be(2, "another member's activity is untouched");
        (await OthersOnAsync(member)).Should().Be(2,
            "what others did to the member's content stays, under its owner: it is their activity");

        (await DimensionsAsync(member)).Should().BeEquivalentTo([(AnalyticsContentType.Post, organisationPost)]);

        (await Factory.EraseModuleAsync(Module, member)).ShouldHoldNothing();

        (await Factory.PreviewAccountErasureAsync(member)).ModulesWithoutErasureProvider.Should().NotContain(Module);
    }

    [Fact]
    public async Task A_fact_about_the_erased_member_records_nothing_and_the_same_fact_about_another_member_does()
    {
        var (member, other) = (await MemberAsync(), await MemberAsync());

        await Factory.EraseModuleAsync(Module, member);
        await Factory.EraseAccountAsync(member);
        await Factory.DrainOutboxAsync();

        var before = await ActivityAsync(other);

        await Factory.PublishFactsAsync(
            Saved(member, Guid.NewGuid(), other),
            Saved(other, Guid.NewGuid(), member),
            GuidePublished(member, Guid.NewGuid()),
            GuidePublished(other, Guid.NewGuid()));
        await Factory.DrainOutboxAsync();

        (await ActivityAsync(other)).Should().Be(before + 2, "the same facts record for a member who is here");
        (await ActivityAsync(member)).Should().Be(0, "and nothing for a member who has gone");

        (await DimensionsAsync(other)).Should().ContainSingle("a guide published by a member who is here is labelled");
        (await DimensionsAsync(member)).Should().BeEmpty("and no copy of a gone member's guide title is kept");
    }

    [Fact]
    public async Task Export_gives_back_what_the_member_did_without_a_key_a_hash_or_another_members_identifier()
    {
        var (member, other) = (await MemberAsync(), await MemberAsync());
        var content = Guid.NewGuid();

        await Factory.PublishFactsAsync(Saved(member, content, other));
        await Factory.DrainOutboxAsync();

        var sections = await Factory.ExportModuleAsync(Module, member);

        sections.Records("saved analytics reports").Should().BeEmpty();
        sections.Records("analytics exports").Should().BeEmpty();

        var activity = sections.Records("activity recorded").Should().ContainSingle().Subject;
        activity.Keys.Should().BeEquivalentTo(["what", "contentType", "contentId", "when", "where", "countryCode"]);
        activity["what"].Should().Be("content.saved");
        activity["contentId"].Should().Be(content);

        sections.AllKeys().Should().NotContain(key =>
            key.Contains("key", StringComparison.OrdinalIgnoreCase)
            || key.Contains("hash", StringComparison.OrdinalIgnoreCase)
            || key.Contains("token", StringComparison.OrdinalIgnoreCase)
            || key.Contains("owner", StringComparison.OrdinalIgnoreCase));

        var values = sections.AllValues();
        values.Should().NotContain(Hasher.Hash(member), "the actor key never leaves");
        values.Should().NotContain(value => value.Contains(other.ToString(), StringComparison.OrdinalIgnoreCase),
            "the owner of what they saved is another member");

        (await Factory.ExportAccountAsync(member)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    // ── Facts ───────────────────────────────────────────────────────────────────────────────

    private async Task<Guid> MemberAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        return auth.User.Id;
    }

    private static CommunityBookmarkAddedIntegrationEvent Saved(Guid actor, Guid content, Guid owner) => new()
    {
        ContentType = "post",
        ContentId = content,
        UserId = actor,
        ContentAuthorId = owner
    };

    private static GuidePublishedIntegrationEvent GuidePublished(Guid author, Guid guide) => new()
    {
        GuideId = guide,
        Slug = $"guide-{guide:N}",
        Title = "Renewing a passport abroad",
        CategoryKey = "immigration",
        Tags = [],
        CountryCode = "NG",
        Language = "en",
        AuthorId = author,
        Version = 1,
        IsFirstPublication = true,
        PublishedAt = DateTimeOffset.UtcNow
    };

    private static CommunityPostPublishedIntegrationEvent PostPublished(Guid author, Guid post, Guid? organisation) => new()
    {
        PostId = post,
        AuthorId = author,
        OrganizationId = organisation,
        Category = "Traffic",
        Urgency = "Normal",
        Visibility = "Public",
        CountryCode = "NG",
        PublishedAt = DateTimeOffset.UtcNow
    };

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private AnalyticsActorHasher Hasher => Factory.Services.GetRequiredService<AnalyticsActorHasher>();

    private Task<int> ActivityAsync(Guid userId)
    {
        var key = Hasher.Hash(userId);

        return Factory.ReadAsync(db => db.Set<AnalyticsEvent>().CountAsync(row => row.ActorKey == key));
    }

    /// <summary>Rows recording somebody else's activity on what the member owns.</summary>
    private Task<int> OthersOnAsync(Guid userId)
    {
        var key = Hasher.Hash(userId);

        return Factory.ReadAsync(db => db.Set<AnalyticsEvent>()
            .CountAsync(row => row.OwnerUserId == userId && row.ActorKey != key));
    }

    /// <summary>
    /// A business's reporting title is its name, and a page listed as a person is called by theirs
    /// (22 Dec 2026).
    /// </summary>
    [Fact]
    public async Task The_reporting_copy_of_a_business_goes_with_its_owner()
    {
        var (member, other) = (await MemberAsync(), await MemberAsync());
        var (theirs, somebodyElses) = (Guid.NewGuid(), Guid.NewGuid());

        await Factory.PublishFactsAsync(BusinessPublished(member, theirs), BusinessPublished(other, somebodyElses));
        await Factory.DrainOutboxAsync();
        (await DimensionsAsync(member)).Should().Contain((AnalyticsContentType.Provider, theirs));

        await Factory.EraseModuleAsync(Module, member);

        (await DimensionsAsync(member)).Should().BeEmpty();
        (await DimensionsAsync(other)).Should().Contain((AnalyticsContentType.Provider, somebodyElses));
    }

    private static ProviderPublishedIntegrationEvent BusinessPublished(Guid owner, Guid business) => new()
    {
        ProviderId = business,
        OwnerId = owner,
        ProviderType = "Individual",
        CategoryId = Guid.NewGuid(),
        Name = "Efua Mensah",
        Visibility = "Public",
        CountryCode = "GB",
        PublishedAt = DateTimeOffset.UtcNow
    };

    private Task<List<(AnalyticsContentType, Guid)>> DimensionsAsync(Guid userId) =>
        Factory.ReadAsync(async db => (await db.Set<AnalyticsContentDimension>().AsNoTracking()
                .Where(row => row.OwnerUserId == userId)
                .Select(row => new { row.ContentType, row.ContentId })
                .ToListAsync())
            .Select(row => (row.ContentType, row.ContentId))
            .ToList());
}

