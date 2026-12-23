using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Operations.Privacy;
using Diaspora.Persistence.Identity;
using Diaspora.Platform.Messaging.Outbox.Model;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// What somebody left for a while when they deleted their account goes when its time is up (23 Dec 2026): the whole way,
/// from what staff decide to the pass that runs every hour.
/// <para>
/// The first run of Identity's own erasure needs a PostgreSQL sequence, so here the account itself is emptied the way
/// <see cref="ErasureTestDriver"/> does it. Everything else about the first run, and the whole of every later one, is
/// the platform's. <see cref="ErasureFollowUpPostgresTests"/> goes the way without that help.
/// </para>
/// <para>
/// The host is shared, so what a pass did is read from the rows of one account and never from how many it went through.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class ErasureFollowUpTests : PooledIdentityTestBase
{
    private const string Moderation = "/api/v1/trust/moderation";

    /// <summary>One thing somebody published, and words that are in it and nowhere else.</summary>
    private sealed record Thing(string ContentType, string Schema, Guid Id, string Words);

    public ErasureFollowUpTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// A post, a guide, something for sale and a business, all in front of staff when their owner leaves. Nothing goes
    /// while nobody has decided, and the account is asked about again the day after. It makes no difference which way
    /// staff then decide.
    /// </summary>
    [Fact]
    public async Task What_waits_for_a_review_goes_with_the_first_pass_after_it_has_ended()
    {
        var (leaving, staying) = (await PersonAsync(), await PersonAsync());
        var (theirs, neighbours) = (await PublishAsync(leaving), await PublishAsync(staying));
        await Factory.DrainOutboxAsync();
        await SignInAsRoleAsync("Moderator");
        var reviews = await TakeDownAsync(theirs);
        await TakeDownAsync(neighbours);
        await Factory.DrainOutboxAsync();
        var untouched = await FieldsAsync(neighbours);

        await EraseAsync(leaving);
        (await FollowUpsAsync(leaving)).Keys.Should().Equal(ErasureFollowUpKind.Review, ErasureFollowUpKind.Complaints);
        await TimeIsUpAsync(leaving, ErasureFollowUpKind.Review);
        await PassAsync();

        (await LeftOfAsync(theirs)).Should().Equal(theirs.Select(thing => thing.ContentType), "nobody has decided yet");
        (await FollowUpsAsync(leaving))[ErasureFollowUpKind.Review]
            .Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(1), TimeSpan.FromMinutes(5), "it is asked about again");

        // Somebody else on the staff agrees about the first two, and thinks that there is nothing wrong with the others.
        await SignInAsRoleAsync("Moderator");

        foreach (var (review, index) in reviews.Select((review, index) => (review, index)))
        {
            await StaffAsync($"queue/{review}/second-review", new { confirm = index < 2, note = "I looked at it as well." });
        }

        await Factory.DrainOutboxAsync();
        await TimeIsUpAsync(leaving, ErasureFollowUpKind.Review);
        await PassAsync();

        (await LeftOfAsync(theirs)).Should().BeEmpty("there is nothing left to wait for");
        (await ThereAsync(theirs)).Should().Equal([ModerationContentTypes.Provider],
            "a business is closed and emptied, because people have written reviews of it and paid it");
        (await FollowUpsAsync(leaving)).Keys.Should().Equal([ErasureFollowUpKind.Complaints],
            "the question is answered, and the twelve months are still to come");

        (await FieldsAsync(neighbours)).Should().BeEquivalentTo(untouched, "nobody has decided about theirs");
    }

    /// <summary>
    /// Everything that was kept for complaints goes, whoever wrote it. The books stay, the account goes on being nobody,
    /// and nobody hears of it: there is nobody to tell.
    /// </summary>
    [Fact]
    public async Task Twelve_months_later_everything_kept_for_complaints_goes_and_nobody_hears_of_it()
    {
        var (leaving, staying) = (await PersonAsync(), await PersonAsync());
        await Factory.DrainOutboxAsync();
        await Factory.KeepOneOfEverythingAsync(leaving.Id);

        // Whoever leaves was on the staff and proposed something about the other. That is the other's history.
        await Factory.KeepOneOfEverythingAsync(staying.Id, proposedBy: leaving.Id);
        var address = (await AccountAsync(leaving)).Email!.Value;

        await EraseAsync(leaving);
        await Factory.DrainOutboxAsync();
        var (kept, neighbours) = (
            await Factory.KeptForComplaintsAsync(leaving.Id), await Factory.KeptForComplaintsAsync(staying.Id));
        var (books, account, messages) = (
            await Factory.StatementAsync(leaving.Id), await AccountAsync(leaving), await MessagesAboutAsync(leaving));

        kept.Should().OnlyContain(row => row.Value > 0, "all of it was kept");
        books.Should().NotBeEmpty();

        // The hour after. Its time is not up.
        await PassAsync();
        (await Factory.KeptForComplaintsAsync(leaving.Id)).Should().Equal(kept);

        await TimeIsUpAsync(leaving, ErasureFollowUpKind.Complaints);
        await PassAsync();

        (await Factory.KeptForComplaintsAsync(leaving.Id)).Should().OnlyContain(row => row.Value == 0);
        (await FollowUpsAsync(leaving)).Should().BeEmpty("there is nothing left to come back for");

        (await Factory.StatementAsync(leaving.Id)).Should().Equal(books, "money records are kept for seven years");
        var after = await AccountAsync(leaving);
        (after.PhoneNumber, after.FullName, after.DeletedAt).Should().Be(
            (account.PhoneNumber, account.FullName, account.DeletedAt), "it was erased once");
        await Factory.DrainOutboxAsync();
        (await MessagesAboutAsync(leaving)).Should().Equal(messages, "no other part of the platform is told a second time");
        Factory.AccountDeletionMail.To(address).Should().BeEmpty();

        (await Factory.KeptForComplaintsAsync(staying.Id)).Should().Equal(neighbours);
    }

    // ── Steps ────────────────────────────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    private static async Task<List<Thing>> PublishAsync(ListingPerson owner)
    {
        var words = Enumerable.Range(0, 4).Select(_ => PublishedThingsTestDriver.UniqueWords()).ToList();

        return
        [
            new(ModerationContentTypes.CommunityPost, "community", await owner.PublishPostAsync(words[0]), words[0]),
            new(ModerationContentTypes.Guide, "guides", await owner.PublishGuideAsync(words[1]), words[1]),
            new(ModerationContentTypes.MarketplaceListing, "marketplace", await owner.PublishListingAsync(words[2]), words[2]),
            new(ModerationContentTypes.Provider, "providers", await owner.PublishBusinessAsync(words[3]), words[3]),
        ];
    }

    /// <summary>
    /// Whoever of the staff is signed in takes every other one down for good, and only hides the rest. Somebody else has
    /// to agree to both, and the queue says so in two ways: a removal is still open, and something hidden is decided.
    /// </summary>
    private async Task<List<Guid>> TakeDownAsync(IEnumerable<Thing> things)
    {
        var reviews = new List<Guid>();

        foreach (var (thing, index) in things.Select((thing, index) => (thing, index)))
        {
            const string because = "It asks for money in advance.";
            var (outcome, status, waitsFor) = index % 2 == 0
                ? ("Remove", "Escalated", "RemovalProposal")
                : ("HidePendingReview", "Rejected", "StaffInitiated");
            var review = (await StaffAsync("cases", new
            {
                contentType = thing.ContentType, contentId = thing.Id, reasonCode = "FraudOrScam", note = because
            })).GetProperty("itemId").GetGuid();

            await StaffAsync($"queue/{review}/assign", new { });
            var decided = await StaffAsync(
                $"queue/{review}/decision", new { outcome, reasonCode = "FraudOrScam", note = because });
            (decided.GetProperty("status").GetString(), decided.GetProperty("secondReview").GetString())
                .Should().Be((status, waitsFor));
            reviews.Add(review);
        }

        return reviews;
    }

    private async Task<JsonElement> StaffAsync(string path, object body) =>
        await ListingsTestDriver.DataAsync(
            await HttpClient.PostAsJsonAsync($"{Moderation}/{path}", body, ListingsTestDriver.JsonOptions));

    /// <summary>The deletion as the sweep does it, but for the account's own row and the last email.</summary>
    private async Task EraseAsync(ListingPerson member)
    {
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        using var scope = Factory.Services.CreateScope();

        // The platform's own, which this host keeps behind the one the rest of the suite deletes accounts with.
        var receipt = await scope.ServiceProvider.GetRequiredService<AccountErasureService>().EraseAsync(member.Id);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        receipt.Failures.Should().Equal([IdentityPrivacy.Module], "everything else ran, and Identity needs a sequence");

        await Factory.EraseAccountAsync(member.Id);

        var complaints = scope.ServiceProvider.GetRequiredService<IErasureRetention>().Complaints;
        await Factory.ChangeAsync(db =>
        {
            db.AddRange(ErasureFollowUpPass.For(
                UserId.From(member.Id), receipt with { Failures = [] }, DateTimeOffset.UtcNow, complaints));

            return Task.CompletedTask;
        });
    }

    private Task<AccountErasurePass> PassAsync() =>
        Factory.Services.GetServices<IHostedService>().OfType<AccountErasureSweep>().Single().RunOnceAsync();

    /// <summary>As if the day had come on which an account is gone through again.</summary>
    private Task TimeIsUpAsync(ListingPerson member, ErasureFollowUpKind kind) =>
        Factory.ChangeAsync(async db =>
            (await db.Set<ErasureFollowUp>()
                .SingleAsync(row => row.UserId == UserId.From(member.Id) && row.Kind == kind))
            .AskAgainAt(DateTimeOffset.UtcNow.AddMinutes(-1)));

    // ── What is there ────────────────────────────────────────────────────────────────────────

    /// <summary>When an account is gone through again, by what for, the first of them first.</summary>
    private Task<SortedDictionary<ErasureFollowUpKind, DateTimeOffset>> FollowUpsAsync(ListingPerson member) =>
        Factory.ReadAsync(async db => new SortedDictionary<ErasureFollowUpKind, DateTimeOffset>(
            await db.Set<ErasureFollowUp>().AsNoTracking()
                .Where(row => row.UserId == UserId.From(member.Id))
                .ToDictionaryAsync(row => row.Kind, row => row.DueAt)));

    /// <summary>Which of these still have their words somewhere in the module they belong to.</summary>
    private async Task<List<string>> LeftOfAsync(IEnumerable<Thing> things)
    {
        var left = new List<string>();

        foreach (var thing in things)
        {
            if ((await Factory.TablesHoldingAsync(thing.Words, thing.Schema)).Count > 0)
            {
                left.Add(thing.ContentType);
            }
        }

        return left;
    }

    /// <summary>Which of these still have a row at all.</summary>
    private Task<List<string>> ThereAsync(List<Thing> things) =>
        Factory.ReadAsync(async db =>
        {
            var there = new List<string>();

            foreach (var thing in things)
            {
                var id = thing.Id;
                var found = thing.ContentType switch
                {
                    ModerationContentTypes.CommunityPost => await db.Set<CommunityPost>().IgnoreQueryFilters()
                        .AnyAsync(row => row.Id == CommunityPostId.From(id)),
                    ModerationContentTypes.Guide => await db.Set<Guide>().IgnoreQueryFilters()
                        .AnyAsync(row => row.Id == GuideId.From(id)),
                    ModerationContentTypes.MarketplaceListing => await db.Set<MarketplaceListing>().IgnoreQueryFilters()
                        .AnyAsync(row => row.Id == MarketplaceListingId.From(id)),
                    _ => await db.Set<Provider>().IgnoreQueryFilters().AnyAsync(row => row.Id == ProviderId.From(id))
                };

                if (found)
                {
                    there.Add(thing.ContentType);
                }
            }

            return there;
        });

    private async Task<List<Dictionary<string, string>>> FieldsAsync(List<Thing> things)
    {
        var (post, guide, listing, business) = (
            CommunityPostId.From(things[0].Id), GuideId.From(things[1].Id),
            MarketplaceListingId.From(things[2].Id), ProviderId.From(things[3].Id));

        return
        [
            await Factory.FieldsAsync<CommunityPost>(row => row.Id == post),
            await Factory.FieldsAsync<Guide>(row => row.Id == guide),
            await Factory.FieldsAsync<MarketplaceListing>(row => row.Id == listing),
            await Factory.FieldsAsync<Provider>(row => row.Id == business),
        ];
    }

    private Task<User> AccountAsync(ListingPerson member) =>
        Factory.ReadAsync(db => db.Set<User>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(user => user.Id == UserId.From(member.Id)));

    /// <summary>Everything that one part of the platform has told another with this account in it.</summary>
    private Task<List<string>> MessagesAboutAsync(ListingPerson member) =>
        Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(message => message.Payload.Contains(member.Id.ToString()))
            .OrderBy(message => message.Sequence)
            .Select(message => message.EventType)
            .ToListAsync());
}
