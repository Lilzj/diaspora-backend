using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Bookmarks.V1.Savers;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Bookmarks.Domain;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Bookmarks — 21 Dec 2026.
/// <para>
/// A member's bookmarks are their own notes to themselves and go with them. Other members' bookmarks of
/// the same things are theirs and stay, and the saver directory Automation asks ("who saved this guide")
/// stops naming the member the moment their rows are gone.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class BookmarksPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Bookmarks";
    private const string DataSet = "bookmarks";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public BookmarksPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_deletes_the_members_bookmarks_and_leaves_everybody_elses()
    {
        var (member, memberId) = await MemberAsync();
        var (other, otherId) = await MemberAsync();

        var shared = Guid.NewGuid();
        var alone = Guid.NewGuid();

        await SaveAsync(member, "guide", shared, "Read before the move");
        await SaveAsync(member, "event", alone, null);
        await SaveAsync(other, "guide", shared, "Mine too");

        (await SaversAsync("guide", shared)).Should().BeEquivalentTo(new[] { memberId, otherId },
            "both saved it, so the directory names both before the erasure");

        var preview = await Factory.PreviewModuleAsync(Module, memberId);
        preview.Outcome(DataSet).Should().Be((ErasureOutcome.Deleted, 2));

        var erased = await Factory.EraseModuleAsync(Module, memberId);
        preview.ShouldMatchErasure(erased);

        (await Factory.ReadAsync(db => db.Set<Bookmark>().IgnoreQueryFilters()
                .CountAsync(row => row.UserId == UserId.From(memberId))))
            .Should().Be(0, "the member's bookmarks are gone");

        (await Factory.ReadAsync(db => db.Set<Bookmark>().IgnoreQueryFilters()
                .SingleAsync(row => row.UserId == UserId.From(otherId))))
            .Note.Should().Be("Mine too", "another member's bookmark of the same guide is theirs");

        (await SaversAsync("guide", shared)).Should().Equal(new[] { otherId },
            "the directory stops naming a member whose rows are gone");

        (await Factory.EraseModuleAsync(Module, memberId)).ShouldHoldNothing();

        (await Factory.PreviewAccountErasureAsync(memberId)).ModulesWithoutErasureProvider
            .Should().NotContain(Module);
    }

    [Fact]
    public async Task Export_gives_back_what_was_saved_and_nothing_else()
    {
        var (member, memberId) = await MemberAsync();
        var target = Guid.NewGuid();

        await SaveAsync(member, "guide", target, "Visa checklist");

        var sections = await Factory.ExportModuleAsync(Module, memberId);

        var record = sections.Records(DataSet).Should().ContainSingle().Subject;

        record.Keys.Should().BeEquivalentTo(new[] { "targetType", "targetId", "note", "createdAt" },
            "the four fields, and no identifier of the member or of the row");
        record["targetType"].Should().Be("guide");
        record["targetId"].Should().Be(target.ToString());
        record["note"].Should().Be("Visa checklist");
        record["createdAt"].Should().BeOfType<DateTimeOffset>();

        (await Factory.ExportAccountAsync(memberId)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// Bookmarks is written to by its member and nothing else: no consumer of any fact. So the erasure
    /// announces nothing, and a fact about the member delivered afterwards puts nothing back.
    /// </summary>
    [Fact]
    public async Task Nothing_is_announced_by_the_erasure_and_nothing_comes_back_after_it()
    {
        var (member, memberId) = await MemberAsync();

        await SaveAsync(member, "guide", Guid.NewGuid(), null);
        await Factory.DrainOutboxAsync();

        var before = await PendingAboutAsync(memberId);

        await Factory.EraseModuleAsync(Module, memberId);

        (await PendingAboutAsync(memberId)).Should().BeEquivalentTo(before,
            "deleting a bookmark tells nobody anything");

        await Factory.EraseAccountAsync(memberId);
        await Factory.PublishFactsAsync(new UserAccessStateChangedIntegrationEvent
        {
            UserId = memberId,
            FromState = "LimitedAccess",
            ToState = "Suspended",
            Reason = "PolicyViolation"
        });
        await Factory.DrainOutboxAsync();

        (await Factory.ReadAsync(db => db.Set<Bookmark>().IgnoreQueryFilters()
                .CountAsync(row => row.UserId == UserId.From(memberId))))
            .Should().Be(0);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private async Task<(HttpClient Client, Guid UserId)> MemberAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return (client, auth.User.Id);
    }

    private static async Task SaveAsync(HttpClient client, string targetType, Guid targetId, string? note)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/bookmarks", new { targetType, targetId = targetId.ToString(), note }, JsonOptions);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    /// <summary>The messages waiting in the outbox that name the member, by identity.</summary>
    private async Task<IReadOnlyList<Guid>> PendingAboutAsync(Guid memberId) =>
        [.. (await Factory.PendingOutboxAsync(limit: 500))
            .Where(message => message.Payload.Contains(memberId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => message.MessageId)];

    private async Task<IReadOnlyList<Guid>> SaversAsync(string targetType, Guid targetId)
    {
        using var scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ISaverDirectory>()
            .ListSaversAsync(targetType, targetId, limit: 100);
    }
}
