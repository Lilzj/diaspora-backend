using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Marketplace;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A seller and a listing, from asking Trust for a check to what their page then says — 22 Dec 2026.
/// <para>
/// Until this date neither could be checked. Trust refused every ask, because Marketplace did not say what kind
/// of document it was sending. Had one got through, a refusal would have been final: the page's own id went with
/// the ask, and Trust answers that id with the case it has already decided.
/// </para>
/// <para>
/// Who is told how a check stands is in <see cref="ListingVerificationDisclosureTests"/>. A seller's page has no
/// field for it, so here the state is read from the row.
/// </para>
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class MarketplaceVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Root = "/api/v1/marketplace";
    private const string Seller = "seller";
    private const string Listing = "listing";

    /// <summary>What a page says when nothing stands behind it, whatever has been asked or decided.</summary>
    private static readonly Told NothingProven = new(false, null);

    public MarketplaceVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(Seller, "Business")]
    [InlineData(Listing, "Organization")]
    public async Task An_approved_check_is_shown_to_everybody(string kind, string badge)
    {
        var subject = await SubjectAsync(kind);
        var stranger = await MemberAsync();
        var asked = await AskAsync(subject);

        (await ReadAsync(stranger, subject)).Should().Be(NothingProven, "nobody has decided anything yet");

        await DecideAsync(asked, Approve);

        foreach (var reader in new[] { subject.Owner, stranger, SignedOut() })
        {
            (await ReadAsync(reader, subject)).Should().Be(new Told(true, badge));
        }
    }

    [Theory]
    [InlineData(Seller, "Rejected")]
    [InlineData(Seller, "Revoked")]
    [InlineData(Seller, "Expired")]
    [InlineData(Listing, "Rejected")]
    [InlineData(Listing, "Revoked")]
    [InlineData(Listing, "Expired")]
    public async Task A_check_that_failed_leaves_no_badge_and_is_not_told_to_other_readers(string kind, string outcome)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        if (outcome == "Rejected")
        {
            await DecideAsync(asked, Refuse);
        }
        else
        {
            await DecideAsync(asked, Approve);
            await (outcome == "Revoked" ? DecideAsync(asked, Withdraw) : LapseAsync(asked));
        }

        // Nobody refused a check that ran out, so there is simply nothing behind the page any more.
        var mark = await MarkAsync(subject);
        mark.State.ToString().Should().Be(outcome == "Expired" ? "None" : outcome);
        mark.Reason.Should().NotBeNullOrEmpty("the seller is owed one");
        (await ReadAsync(subject.Owner, subject)).Should().Be(NothingProven);

        foreach (var reader in new[] { await MemberAsync(), SignedOut() })
        {
            (await ReadAsync(reader, subject)).Should().Be(NothingProven);

            var body = await reader.Client.GetStringAsync(subject.Page);
            body.Should().NotContain(outcome).And.NotContain(mark.Reason);
        }
    }

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task Asking_again_after_a_refusal_opens_a_new_check(string kind)
    {
        var subject = await SubjectAsync(kind);
        var refused = await AskAsync(subject);
        await DecideAsync(refused, Refuse);

        var asked = await AskAsync(subject);

        asked.Should().NotBe(refused, "a decided case is never looked at again");

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).IsVerified.Should().BeTrue();
    }

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task Asking_twice_is_refused_while_the_first_check_is_open(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        var again = await subject.Owner.Client.PostAsJsonAsync(subject.Ask, await EvidenceAsync(subject.Owner));

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync()).Should().Contain(MarketplaceErrorCodes.VerificationAlreadyPending);

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).IsVerified.Should().BeTrue("the first ask still stands");
    }

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task What_a_reviewer_asks_for_is_sent_by_asking_again(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        await SendWhatWasAskedForAsync(subject.Owner, asked, document =>
            subject.Owner.Client.PostAsJsonAsync(subject.Ask, Evidence(document)));

        var mark = await MarkAsync(subject);
        mark.State.Should().Be(ListingVerificationState.Pending, "it is with the reviewer again");
        mark.VerificationId.Should().Be(asked);

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).IsVerified.Should().BeTrue();
    }

    /// <summary>A decision can be lost on its way here. The page must not wait for it for ever.</summary>
    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task A_decision_nobody_heard_is_repaired_by_asking_again(string kind)
    {
        var subject = await SubjectAsync(kind);
        var unheard = await AskAsync(subject);
        await DecideUnheardAsync(unheard);

        (await MarkAsync(subject)).State.Should().Be(ListingVerificationState.Pending);

        var asked = await AskAsync(subject);

        asked.Should().NotBe(unheard);

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).IsVerified.Should().BeTrue();
    }

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task An_approval_delivered_late_does_not_undo_a_withdrawal(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        await DecideAsync(asked, Approve);
        var granted = await MarkAsync(subject);

        await DecideAsync(asked, Withdraw);
        await RedeliverApprovalAsync(asked, subject.Owner, granted.Badge!, granted.VerifiedAt!.Value);

        (await MarkAsync(subject)).State.Should().Be(ListingVerificationState.Revoked);
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task A_partial_approval_earns_no_badge_until_the_rest_is_approved(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        await DecideAsync(asked, ApproveInPart);

        var mark = await MarkAsync(subject);
        mark.State.Should().Be(ListingVerificationState.None, "it has been decided, so it is not pending");
        mark.Reason.Should().Be(StillNeeded, "the seller is told what to send");
        (await ReadAsync(subject.Owner, subject)).Should().Be(NothingProven);

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).IsVerified.Should().BeTrue();
    }

    /// <summary>Trust reviews people and names a case, so the case is all there is to match on.</summary>
    [Fact]
    public async Task A_seller_and_their_listing_are_checked_separately()
    {
        var listing = await SubjectAsync(Listing);
        var seller = listing with { ListingId = null };

        await AskAsync(seller);
        await DecideAsync(await AskAsync(listing), Approve);

        (await ReadAsync(SignedOut(), listing)).IsVerified.Should().BeTrue();
        (await MarkAsync(seller)).State.Should().Be(ListingVerificationState.Pending, "that case is still open");
    }

    /// <summary>
    /// Somebody selling as themselves is checked as a person, and that needs a selfie, which one module cannot
    /// send for another. So the ask joins the identity check the member has open.
    /// </summary>
    [Fact]
    public async Task An_individual_seller_is_verified_by_their_own_identity_check()
    {
        var subject = await SubjectAsync(Seller, nameof(SellerKind.Individual));

        var alone = await subject.Owner.Client.PostAsJsonAsync(subject.Ask, await EvidenceAsync(subject.Owner));

        alone.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await alone.Content.ReadAsStringAsync()).Should()
            .Contain("selfie").And.NotContain("is not accepted", "the selfie is the only thing missing");

        var identity = await IdentityApiClient.ReadDataAsync<Case>(
            await subject.Owner.Client.PostAsJsonAsync("/api/v1/trust/verifications/identity", new
            {
                documentType = "Passport",
                issueCountry = "NG",
                documentReference = await subject.Owner.Client.UploadDocumentAsync(),
                selfieReference = await subject.Owner.Client.UploadDocumentAsync()
            }));

        (await AskAsync(subject)).Should().Be(identity.VerificationId);

        await DecideAsync(identity.VerificationId, Approve);

        (await ReadAsync(SignedOut(), subject)).Should().Be(new Told(true, "Identity"));
    }

    // ── Asking and reading ───────────────────────────────────────────────────────────────────

    /// <summary>What Trust is asked about: one of the owner's listings, or without one the owner as a seller.</summary>
    private sealed record Subject(Person Owner, Guid SellerId, Guid? ListingId)
    {
        public string Page => ListingId is null ? $"{Root}/sellers/{SellerId}" : $"{Root}/listings/{ListingId}";

        public string Ask => ListingId is null ? $"{Root}/sellers/me/verification" : $"{Page}/verification";
    }

    /// <summary>Asks, and finds the case Trust opened: the route answers without naming it.</summary>
    private async Task<Guid> AskAsync(Subject subject)
    {
        await SucceededAsync(await subject.Owner.Client.PostAsJsonAsync(
            subject.Ask, await EvidenceAsync(subject.Owner)));

        return (await MarkAsync(subject)).VerificationId!.Value;
    }

    private async Task<ListingTrustMark> MarkAsync(Subject subject)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        if (subject.ListingId is { } listingId)
        {
            var listing = MarketplaceListingId.From(listingId);

            return (await context.Set<MarketplaceListing>().AsNoTracking().SingleAsync(row => row.Id == listing)).TrustMark;
        }

        var seller = SellerProfileId.From(subject.SellerId);

        return (await context.Set<SellerProfile>().AsNoTracking().SingleAsync(row => row.Id == seller)).TrustMark;
    }

    private static async Task<Told> ReadAsync(Person reader, Subject subject)
    {
        var page = await IdentityApiClient.ReadDataAsync<Page>(await reader.Client.GetAsync(subject.Page));

        return page.Trust ?? new Told(page.IsVerified, page.Badge);
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A shop with one listing for sale.</summary>
    private async Task<Subject> SubjectAsync(string kind, string sellerKind = nameof(SellerKind.Business))
    {
        var owner = await MemberAsync();
        var listing = await ListingVerificationDisclosureTests.PublishAsync(owner.Client, sellerKind);

        return new Subject(owner, listing.Seller.SellerId, kind == Listing ? listing.ListingId : null);
    }

    // ── Wire shapes, re-declared by hand ─────────────────────────────────────────────────────

    private sealed record Case
    {
        public Guid VerificationId { get; init; }
    }

    /// <summary>A seller's page says it at the top. A listing's page keeps it under <c>trust</c>.</summary>
    private sealed record Page
    {
        public bool IsVerified { get; init; }

        public string? Badge { get; init; }

        public Told? Trust { get; init; }
    }

    private sealed record Told(bool IsVerified, string? Badge);
}
