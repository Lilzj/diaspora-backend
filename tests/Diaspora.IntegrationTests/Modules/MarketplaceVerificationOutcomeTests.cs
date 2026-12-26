using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Marketplace;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.Modules.Trust.Domain;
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
/// <para>
/// An item for sale has a kind of check of its own since 24 Dec 2026. It is about the item: whatever is decided, it
/// says nothing about the person who sells it.
/// </para>
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class MarketplaceVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Root = "/api/v1/marketplace";
    private const string Seller = "seller";
    private const string Listing = "listing";

    /// <summary>What proves an item, as its seller is told and as the reviewer reads it beside the papers.</summary>
    private const string WhatProvesAnItem =
        "A receipt or a registration certificate is enough. A photo of the serial number can be added, but is never "
        + "enough alone.";

    /// <summary>What a page says when nothing stands behind it, whatever has been asked or decided.</summary>
    private static readonly Told NothingProven = new(false, null);

    public MarketplaceVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(Seller, "Business")]
    [InlineData(Listing, "MarketplaceListing")]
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

        var again = await subject.Owner.Client.PostAsJsonAsync(subject.Ask, await ProofAsync(subject));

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
            subject.Owner.Client.PostAsJsonAsync(subject.Ask, subject.Proof(document)));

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

    /// <summary>One person asked for both, so an answer has to say which page it is about.</summary>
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

    // ── Checked more than once ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Asking again used to take the badge off at once, and any answer but a whole approval left the page without one,
    /// although the check that gave it still stood (24 Dec 2026).
    /// </summary>
    [Theory]
    [InlineData(Seller, StillOpen, false)]
    [InlineData(Seller, StillOpen, true)]
    [InlineData(Seller, Refused, false)]
    [InlineData(Seller, Refused, true)]
    [InlineData(Seller, PartlyApproved, false)]
    [InlineData(Listing, StillOpen, false)]
    [InlineData(Listing, StillOpen, true)]
    [InlineData(Listing, Refused, false)]
    [InlineData(Listing, Refused, true)]
    [InlineData(Listing, PartlyApproved, false)]
    public async Task A_second_check_takes_nothing_from_the_first(string kind, string second, bool heardLast) =>
        await TheFirstCheckStandsAsync(PageOf(await SubjectAsync(kind)), second, heardLast);

    [Theory]
    [InlineData(Seller, true)]
    [InlineData(Seller, false)]
    [InlineData(Listing, true)]
    [InlineData(Listing, false)]
    public async Task A_badge_goes_with_the_last_of_two_checks(string kind, bool firstGoesFirst) =>
        await TheLastCheckTakesTheBadgeAsync(PageOf(await SubjectAsync(kind)), firstGoesFirst);

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task The_order_of_the_news_changes_nothing(string kind) =>
        await TheOrderOfTheNewsChangesNothingAsync(PageOf(await SubjectAsync(kind)));

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public async Task The_reviewer_of_a_second_check_is_answered_through_the_page(string kind) =>
        await TheReviewerOfASecondCheckIsAnsweredAsync(PageOf(await SubjectAsync(kind)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_decided_while_a_listing_is_deleted_counts(bool isApproval)
    {
        var listing = await SubjectAsync(Listing);

        await ADeletedPageHearsOfItsCheckAsync(PageOf(listing), listing.Page, isApproval, "restore");
    }

    /// <summary>
    /// A check on a business says nothing about somebody who stopped selling as one. Selling as one again, they are
    /// checked again, and only an approval gives the page its badge (24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task A_seller_who_changed_type_is_shown_what_was_approved_since()
    {
        var seller = await SubjectAsync(Seller);
        await DecideAsync(await AskAsync(seller), Approve);

        await SellAsAsync(nameof(SellerKind.Individual));
        await SellAsAsync(nameof(SellerKind.Business));
        (await ReadAsync(SignedOut(), seller)).Should().Be(NothingProven, "the starting point");

        await DecideAsync(await AskAsync(seller), Refuse);
        (await MarkAsync(seller)).State.Should().Be(ListingVerificationState.Rejected);

        await DecideAsync(await AskAsync(seller), Approve);
        (await ReadAsync(SignedOut(), seller)).Should().Be(new Told(true, "Business"));

        async Task SellAsAsync(string kind) =>
            await SucceededAsync(await seller.Owner.Client.PutAsJsonAsync(
                $"{Root}/sellers/me", new { displayName = "Port Louis Cycles", countryCode = "MU", kind }));
    }

    // ── When its seller is erased ────────────────────────────────────────────────────────────

    /// <summary>
    /// Approved while the seller's account was going, and heard of once it had gone (24 Dec 2026). The check stands and
    /// its news names the listing, which stays because somebody reserved it.
    /// </summary>
    [Fact]
    public async Task A_listing_whose_seller_is_erased_gets_no_badge_afterwards()
    {
        var listing = await SubjectAsync(Listing);
        var buyer = await MemberAsync();
        var asked = await AskAsync(listing);
        await new ListingPerson(buyer.Id, "Ana", buyer.Client).ReserveItemAsync(listing.ListingId!.Value);

        await DecideAsync(asked, Approve, meanwhile: () =>
            Factory.EraseModuleAsync(MarketplaceModuleMetadata.Name, listing.Owner.Id));

        (await MarkAsync(listing)).Should().Be(ListingTrustMark.None);
    }

    // ── What proves an item ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("ProofOfOwnership")]
    [InlineData("ProofOfOwnership", "SerialNumberPhoto")]
    public async Task A_receipt_or_a_registration_certificate_proves_an_item(params string[] papers)
    {
        var listing = await SubjectAsync(Listing);

        var check = await CheckAsync(await AskAsync(listing, await PapersAsync(listing.Owner, papers)));

        check.Type.ToString().Should().Be("MarketplaceListing");
        check.Documents.Select(document => document.DocumentType.ToString()).Should().BeEquivalentTo(papers);
    }

    /// <summary>
    /// Anybody who holds the item can take a photo of its serial number. A file that nobody named could be one, so it
    /// does not count either.
    /// </summary>
    /// <param name="paper">Empty is a paper without a name. Null is a file sent where it cannot have one.</param>
    [Theory]
    [InlineData("SerialNumberPhoto")]
    [InlineData("Passport")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Without_one_of_them_the_seller_is_told_what_is_needed(string? paper)
    {
        var listing = await SubjectAsync(Listing);

        var refusal = await listing.Owner.Client.PostAsJsonAsync(listing.Ask, paper is null
            ? await EvidenceAsync(listing.Owner)
            : await PapersAsync(listing.Owner, paper));

        refusal.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refusal.Content.ReadAsStringAsync()).Should().Contain(WhatProvesAnItem);
        (await MarkAsync(listing)).State.Should().Be(ListingVerificationState.None, "a refused ask changes nothing");
    }

    /// <summary>The reviewer has the receipt already, so the photo is not alone.</summary>
    [Fact]
    public async Task A_photo_of_the_serial_number_can_follow_the_receipt()
    {
        var listing = await SubjectAsync(Listing);
        var asked = await AskAsync(listing);
        await DecideAsync(asked, AskForMore);

        (await AskAsync(listing, await PapersAsync(listing.Owner, "SerialNumberPhoto"))).Should().Be(asked);

        var check = await CheckAsync(asked);
        check.Status.Should().Be(VerificationStatus.Pending, "it is with the reviewer again");
        check.Documents.Select(document => document.DocumentType.ToString())
            .Should().BeEquivalentTo("ProofOfOwnership", "SerialNumberPhoto");
    }

    /// <summary>A receipt is compared with an item, and until 24 Dec 2026 nothing said which one it was for.</summary>
    [Fact]
    public async Task The_reviewer_is_told_which_item_it_is_and_what_proves_it()
    {
        var listing = await SubjectAsync(Listing);
        var asked = await AskAsync(listing);

        var reviewer = await ReadSheetAsync(await ReviewerAsync(), asked);

        reviewer.Verification.Should().Be(
            new About { SubjectType = "MarketplaceListing", SubjectId = listing.ListingId });
        reviewer.SubjectDetails.Should().Contain("listingTitle=Road bicycle");
        reviewer.WhatProvesIt.Should().Be(WhatProvesAnItem);

        var seller = await ReadSheetAsync(listing.Owner, asked);

        seller.Should().Be(
            reviewer with { SubjectDetails = null, MemberName = null }, "the rest is about their own listing");
    }

    // ── What it says about the seller ────────────────────────────────────────────────────────

    /// <summary>
    /// Trust gives by the kind of check, and an item was checked as an organisation. So approving one put "Verified
    /// organisation" on the profile of whoever sells it, and withdrawing it took that from somebody who does run one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_check_on_an_item_changes_nothing_on_the_sellers_own_profile(bool runsAnOrganisation)
    {
        var listing = await SubjectAsync(Listing);

        if (runsAnOrganisation)
        {
            await DecideAsync(await AskAboutSomethingTheyRunAsync(listing.Owner, "Organization"), Approve);
        }

        var before = await ProfileAsync(listing.Owner);
        before.Badges.Any(badge => badge.Type == "VerifiedOrganization").Should().Be(runsAnOrganisation, "the starting point");

        var asked = await AskAsync(listing);
        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), listing)).IsVerified.Should().BeTrue();
        (await ProfileAsync(listing.Owner)).Should().BeEquivalentTo(before);

        await DecideAsync(asked, Withdraw);

        (await ReadAsync(SignedOut(), listing)).Should().Be(NothingProven);
        (await ProfileAsync(listing.Owner)).Should().BeEquivalentTo(before);
    }

    // ── Somebody who sells as themselves ─────────────────────────────────────────────────────

    // Their page shows the name on their passport here. SellerPageNameTests has the pages with another one.

    /// <summary>They are checked as a person, and Trust may have done that already.</summary>
    [Fact]
    public async Task An_individual_whose_identity_is_verified_sends_nothing_again()
    {
        var subject = await SubjectAsync(Seller, nameof(SellerKind.Individual));
        var identity = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(identity, Approve);

        (await AskAsync(subject, new { })).Should().Be(identity, "no second check is opened");

        var mark = await MarkAsync(subject);
        mark.VerifiedAt.Should().Be((await CheckAsync(identity)).ReviewedAt, "that is when Trust decided it");
        (await ReadAsync(SignedOut(), subject)).Should().Be(new Told(true, "Identity"));

        (await AskAsync(subject, new { })).Should().Be(identity, "asking again is not refused");
        (await MarkAsync(subject)).Should().Be(mark);

        await DecideAsync(identity, Withdraw);

        (await MarkAsync(subject)).State.Should().Be(ListingVerificationState.Revoked, "the page rests on that check");
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    /// <summary>A new passport is a second check. Their page names one of the two, and used to go with that one.</summary>
    [Fact]
    public async Task An_individual_stays_verified_while_another_identity_check_stands()
    {
        var subject = await SubjectAsync(Seller, nameof(SellerKind.Individual));
        var first = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(first, Approve);
        (await AskAsync(subject, new { })).Should().Be(first);

        var second = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(second, Approve);
        await DecideAsync(first, Withdraw);

        (await ReadAsync(SignedOut(), subject)).Should().Be(new Told(true, "Identity"));
        (await MarkAsync(subject)).VerifiedAt.Should().Be(
            (await CheckAsync(second)).ReviewedAt, "the page rests on the other check now");

        await DecideAsync(second, Withdraw);

        (await MarkAsync(subject)).State.Should().Be(ListingVerificationState.Revoked);
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    /// <summary>
    /// Their page waits for one check, and an appeal gives them back another. Either says who they are (24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task An_individual_is_verified_by_whichever_identity_check_stands()
    {
        var subject = await SubjectAsync(Seller, nameof(SellerKind.Individual));
        var first = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(first, Refuse);
        var second = await AskAsync(subject, new
        {
            evidenceMediaIds = new[] { await subject.Owner.Client.UploadIdentityPhotoAsync() },
            selfieMediaId = await subject.Owner.Client.UploadIdentityPhotoAsync()
        });
        second.Should().NotBe(first);

        await DecideAppealAsync(subject.Owner, first, "Approve");
        (await ReadAsync(SignedOut(), subject)).Should().Be(new Told(true, "Identity"));

        await DecideAsync(second, Refuse);
        (await ReadAsync(SignedOut(), subject)).Should().Be(new Told(true, "Identity"), "the first check stands");

        await DecideAsync(first, Withdraw);
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    [Fact]
    public async Task An_individual_whose_identity_is_not_verified_sends_a_selfie_with_the_ask()
    {
        var subject = await SubjectAsync(Seller, nameof(SellerKind.Individual));
        var licence = await subject.Owner.Client.UploadIdentityPhotoAsync();
        var selfie = await subject.Owner.Client.UploadIdentityPhotoAsync();

        var check = await CheckAsync(await AskAsync(subject, new
        {
            documents = new[] { new { mediaId = licence, documentType = "DriverLicense" } },
            selfieMediaId = selfie
        }));

        check.Type.Should().Be(VerificationType.Identity);
        check.SelfieStorageKey.Should().Be(MediaFileReference.To(selfie));

        var sent = check.Documents.Single();
        sent.MediaId.Should().Be(licence);
        sent.DocumentType.Should().Be(
            VerificationDocumentType.DriverLicense, "the reviewer is told what they said it is");

        (await MarkAsync(subject)).State.Should().Be(ListingVerificationState.Pending);

        await DecideAsync(check.Id.Value, Approve);

        (await ReadAsync(SignedOut(), subject)).Should().Be(new Told(true, "Identity"));
    }

    /// <summary>
    /// The page takes a selfie, so it takes a better one as well, whichever form the check was opened with.
    /// </summary>
    [Theory]
    [InlineData("this page")]
    [InlineData("the Trust Centre")]
    public async Task An_individual_sends_a_reviewer_a_better_selfie_from_this_page(string openedOn)
    {
        var subject = await SubjectAsync(Seller, nameof(SellerKind.Individual));
        var asked = openedOn == "this page"
            ? await AskAsync(subject, new
            {
                evidenceMediaIds = new[] { await subject.Owner.Client.UploadIdentityPhotoAsync() },
                selfieMediaId = await subject.Owner.Client.UploadIdentityPhotoAsync()
            })
            : await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(asked, AskForMore);

        var better = await subject.Owner.Client.UploadIdentityPhotoAsync();
        (await AskAsync(subject, new { selfieMediaId = better })).Should().Be(asked, "it is the same check");

        var check = await CheckAsync(asked);
        check.Status.Should().Be(VerificationStatus.Pending, "it is with the reviewer again");
        check.SelfieStorageKey.Should().Be(MediaFileReference.To(better));
        (await MarkAsync(subject)).State.Should().Be(ListingVerificationState.Pending);

        (await subject.Owner.Client.PostAsJsonAsync(subject.Ask, new { selfieMediaId = better }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "nobody is waiting for it any more");

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).Should().Be(new Told(true, "Identity"));
    }

    /// <summary>
    /// The page was waiting for that very check, so it cannot be told apart from one that is still open by its number.
    /// </summary>
    [Fact]
    public async Task An_identity_approval_nobody_heard_is_repaired_by_asking_again()
    {
        var subject = await SubjectAsync(Seller, nameof(SellerKind.Individual));
        var identity = await AskAboutThemselvesAsync(subject.Owner);
        (await AskAsync(subject)).Should().Be(identity);
        await DecideUnheardAsync(identity);

        (await MarkAsync(subject)).State.Should().Be(ListingVerificationState.Pending);

        (await AskAsync(subject, new { })).Should().Be(identity);

        (await ReadAsync(SignedOut(), subject)).IsVerified.Should().BeTrue();
    }

    /// <summary>
    /// Asked without a selfie, it is refused and says so. While an identity check of theirs is open, the ask joins that
    /// one instead of opening a second.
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

        /// <summary>What proves it. A listing has to say which paper it is, and a seller does not.</summary>
        public object Proof(Guid document) =>
            ListingId is null ? Evidence(document) : Papers((document, "ProofOfOwnership"));
    }

    private static async Task<object> ProofAsync(Subject subject) =>
        subject.Proof(await subject.Owner.Client.UploadIdentityPhotoAsync());

    /// <summary>Asks, and finds the case Trust opened: the route answers without naming it.</summary>
    private async Task<Guid> AskAsync(Subject subject) => await AskAsync(subject, await ProofAsync(subject));

    private async Task<Guid> AskAsync(Subject subject, object sent)
    {
        await SucceededAsync(await subject.Owner.Client.PostAsJsonAsync(subject.Ask, sent));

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

    /// <summary>The page as the shared scenarios see it.</summary>
    private CheckedPage PageOf(Subject subject) => new(
        subject.ListingId ?? subject.SellerId,
        subject.Owner,
        document => subject.Owner.Client.PostAsJsonAsync(subject.Ask, subject.Proof(document)),
        async () => (await ReadAsync(SignedOut(), subject)).IsVerified);

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A shop with one listing for sale.</summary>
    private async Task<Subject> SubjectAsync(string kind, string sellerKind = nameof(SellerKind.Business))
    {
        var owner = await MemberAsync();
        var listing = await ListingVerificationDisclosureTests.PublishAsync(
            owner.Client, sellerKind, sellerKind == nameof(SellerKind.Individual) ? OwnName : "Port Louis Cycles");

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
