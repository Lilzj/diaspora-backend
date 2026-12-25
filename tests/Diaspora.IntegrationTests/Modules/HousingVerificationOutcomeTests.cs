using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Housing;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A landlord and a home, from asking Trust for a check to what their page then says — 22 Dec 2026.
/// <para>
/// Until this date neither could become verified. Trust refused every ask, because Housing did not say what
/// kind of document it was sending, and had one been approved the page would have stayed "Pending" for good:
/// nothing in Housing listened for the answer.
/// </para>
/// <para>
/// A decision against somebody is between them and the safety team. Every reader is told what Trust stands
/// behind; the landlord and staff are told the rest.
/// </para>
/// <para>
/// A home has a kind of check of its own since 24 Dec 2026, with the papers the owner of the platform named. It is
/// about the home: whatever is decided, it says nothing about the person who lets it.
/// </para>
/// </summary>
[Collection(HousingCollection.Name)]
public sealed class HousingVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Root = "/api/v1/housing";
    private const string Landlord = "landlord";
    private const string Home = "home";

    /// <summary>What proves a home, as its landlord is told and as the reviewer reads it beside the papers.</summary>
    private const string WhatProvesAHome =
        "Any one of these is enough: a title deed, a tenancy or management agreement that allows the landlord to let "
        + "the home, or a bill for a tax that only owners pay. UK council tax does not count, because tenants pay it. "
        + "A water or electricity bill can be added, but is never enough alone.";

    /// <summary>What a reader is told about a page nothing stands behind, whatever has been asked or decided.</summary>
    private static readonly Mark NothingProven = new() { State = "Unverified" };

    public HousingVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(Landlord, "Business")]
    [InlineData(Home, "HousingListing")]
    public async Task An_approved_check_reads_verified_to_everybody(string kind, string badge)
    {
        var subject = await SubjectAsync(kind);
        var stranger = await MemberAsync();

        var asked = await AskAsync(subject);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Pending");
        (await ReadAsync(stranger, subject)).Should().Be(NothingProven, "nobody has decided anything yet");

        await DecideAsync(asked, Approve);

        foreach (var reader in new[] { subject.Owner, stranger, SignedOut() })
        {
            var mark = await ReadAsync(reader, subject);

            mark.State.Should().Be("Verified");
            mark.IsVerified.Should().BeTrue();
            mark.Badge.Should().Be(badge);
            mark.DecidedAt.Should().NotBeNull();
        }
    }

    [Theory]
    [InlineData(Landlord, "Rejected")]
    [InlineData(Landlord, "Revoked")]
    [InlineData(Landlord, "Expired")]
    [InlineData(Home, "Rejected")]
    [InlineData(Home, "Revoked")]
    [InlineData(Home, "Expired")]
    public async Task A_check_that_failed_is_told_to_the_landlord_and_to_no_other_reader(string kind, string outcome)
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

        // Nobody refused a check that ran out, so its landlord is simply not verified any more.
        var told = outcome == "Expired" ? "Unverified" : outcome;

        foreach (var reader in new[] { subject.Owner, await StaffAsync() })
        {
            var mark = await ReadAsync(reader, subject);

            mark.State.Should().Be(told);
            mark.IsVerified.Should().BeFalse();
            mark.Badge.Should().BeNull();
            mark.DecidedAt.Should().NotBeNull("the page has heard the answer");
        }

        foreach (var reader in new[] { await MemberAsync(), SignedOut() })
        {
            (await ReadAsync(reader, subject)).Should().Be(NothingProven);
        }
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task Asking_again_after_a_refusal_opens_a_new_check(string kind)
    {
        var subject = await SubjectAsync(kind);
        var refused = await AskAsync(subject);
        await DecideAsync(refused, Refuse);

        var asked = await AskAsync(subject);

        asked.Should().NotBe(refused, "a decided case is never looked at again");
        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Pending");

        await DecideAsync(asked, Approve);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Verified");
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task Asking_twice_is_refused_while_the_first_check_is_open(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        var again = await subject.Owner.Client.PostAsJsonAsync(subject.Ask, await ProofAsync(subject));

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync()).Should().Contain(HousingErrorCodes.VerificationAlreadyPending);

        await DecideAsync(asked, Approve);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Verified", "the first ask still stands");
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task What_a_reviewer_asks_for_is_sent_by_asking_again(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        await SendWhatWasAskedForAsync(subject.Owner, asked, document =>
            subject.Owner.Client.PostAsJsonAsync(subject.Ask, subject.Proof(document)));

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Pending", "it is with the reviewer again");

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).State.Should().Be("Verified");
    }

    /// <summary>
    /// The repair for a page stuck at "Pending" since before Housing listened. Trust's own
    /// <c>reapply-outcome</c> cannot do it: it settles the member's standing and publishes no outcome.
    /// </summary>
    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task A_decision_nobody_heard_is_repaired_by_asking_again(string kind)
    {
        var subject = await SubjectAsync(kind);
        var unheard = await AskAsync(subject);
        await DecideUnheardAsync(unheard);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Pending");

        var asked = await AskAsync(subject);

        asked.Should().NotBe(unheard);
        await DecideAsync(asked, Approve);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Verified");
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task An_approval_delivered_late_does_not_undo_a_withdrawal(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        await DecideAsync(asked, Approve);
        var granted = await ReadAsync(subject.Owner, subject);

        await DecideAsync(asked, Withdraw);
        await RedeliverApprovalAsync(asked, subject.Owner, granted.Badge!, granted.DecidedAt!.Value);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Revoked");
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task A_partial_approval_earns_no_badge_until_the_rest_is_approved(string kind)
    {
        var subject = await SubjectAsync(kind);
        var asked = await AskAsync(subject);

        await DecideAsync(asked, ApproveInPart);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Unverified", "it has been decided, so it is not pending");

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).State.Should().Be("Verified");
    }

    /// <summary>One person asked for both, so an answer has to say which page it is about.</summary>
    [Fact]
    public async Task A_landlord_and_their_home_are_checked_separately()
    {
        var home = await SubjectAsync(Home);
        var landlord = home with { Ask = $"{Root}/landlords/me/verification", Page = home.LandlordPage };

        await AskAsync(landlord);
        await DecideAsync(await AskAsync(home), Approve);

        (await ReadAsync(home.Owner, home)).State.Should().Be("Verified");
        (await ReadAsync(home.Owner, landlord)).State.Should().Be("Pending", "that case is still open");
    }

    // ── Checked more than once ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Asking again used to take the badge off at once, and any answer but a whole approval left the page without one,
    /// although the check that gave it still stood (24 Dec 2026).
    /// </summary>
    [Theory]
    [InlineData(Landlord, StillOpen, false)]
    [InlineData(Landlord, StillOpen, true)]
    [InlineData(Landlord, Refused, false)]
    [InlineData(Landlord, Refused, true)]
    [InlineData(Landlord, PartlyApproved, false)]
    [InlineData(Home, StillOpen, false)]
    [InlineData(Home, StillOpen, true)]
    [InlineData(Home, Refused, false)]
    [InlineData(Home, Refused, true)]
    [InlineData(Home, PartlyApproved, false)]
    public async Task A_second_check_takes_nothing_from_the_first(string kind, string second, bool heardLast) =>
        await TheFirstCheckStandsAsync(PageOf(await SubjectAsync(kind)), second, heardLast);

    [Theory]
    [InlineData(Landlord, true)]
    [InlineData(Landlord, false)]
    [InlineData(Home, true)]
    [InlineData(Home, false)]
    public async Task A_badge_goes_with_the_last_of_two_checks(string kind, bool firstGoesFirst) =>
        await TheLastCheckTakesTheBadgeAsync(PageOf(await SubjectAsync(kind)), firstGoesFirst);

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task The_order_of_the_news_changes_nothing(string kind) =>
        await TheOrderOfTheNewsChangesNothingAsync(PageOf(await SubjectAsync(kind)));

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Home)]
    public async Task The_reviewer_of_a_second_check_is_answered_through_the_page(string kind) =>
        await TheReviewerOfASecondCheckIsAnsweredAsync(PageOf(await SubjectAsync(kind)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_decided_while_a_home_is_deleted_counts(bool isApproval)
    {
        var home = await SubjectAsync(Home);

        await ADeletedPageHearsOfItsCheckAsync(PageOf(home), home.Page, isApproval, "restore");
    }

    // ── When its landlord is erased ──────────────────────────────────────────────────────────

    /// <summary>
    /// Approved while the landlord's account was going, and heard of once it had gone (24 Dec 2026). The check stands
    /// and its news names the home, which stays because somebody asked to view it.
    /// </summary>
    [Fact]
    public async Task A_home_whose_landlord_is_erased_gets_no_badge_afterwards()
    {
        var home = await SubjectAsync(Home);
        var seeker = await MemberAsync();
        await new ListingPerson(seeker.Id, "Ana", seeker.Client).AskToViewAsync(home.PageId);
        var asked = await AskAsync(home);

        await DecideAsync(asked, Approve, meanwhile: () =>
            Factory.EraseModuleAsync(HousingModuleMetadata.Name, home.Owner.Id));

        (await Factory.ReadAsync(context => context.Set<HousingListing>()
            .SingleAsync(row => row.Id == HousingListingId.From(home.PageId))))
            .TrustMark.Should().Be(HousingTrustMark.Unverified);
    }

    // ── What proves a home ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("TitleDeed")]
    [InlineData("AgreementAllowingLetting")]
    [InlineData("OwnerOnlyTaxBill")]
    [InlineData("TitleDeed", "UtilityBill")]
    public async Task One_of_three_papers_proves_a_home(params string[] papers)
    {
        var home = await SubjectAsync(Home);

        var check = await CheckAsync(await AskAsync(home, await PapersAsync(home.Owner, papers)));

        check.Type.ToString().Should().Be("HousingListing");
        check.Documents.Select(document => document.DocumentType.ToString()).Should().BeEquivalentTo(papers);
    }

    /// <summary>
    /// A tenant has a water bill and a passport too. A file that nobody named could be either, so it does not count.
    /// </summary>
    [Theory]
    [InlineData("UtilityBill")]
    [InlineData("Passport")]
    [InlineData(null)]
    public async Task Without_one_of_them_the_landlord_is_told_what_is_needed(string? paper)
    {
        var home = await SubjectAsync(Home);

        var refusal = await home.Owner.Client.PostAsJsonAsync(home.Ask, paper is null
            ? await EvidenceAsync(home.Owner)
            : await PapersAsync(home.Owner, paper));

        refusal.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refusal.Content.ReadAsStringAsync()).Should().Contain(WhatProvesAHome);
        (await ReadAsync(home.Owner, home)).Should().Be(NothingProven, "a refused ask changes nothing");
    }

    /// <summary>A deed is compared with a home, and until 24 Dec 2026 nothing said which one it was for.</summary>
    [Fact]
    public async Task The_reviewer_is_told_which_home_it_is_and_what_proves_it()
    {
        var home = await SubjectAsync(Home);
        var asked = await AskAsync(home);

        var reviewer = await ReadSheetAsync(await ReviewerAsync(), asked);

        reviewer.Verification.Should().Be(new About { SubjectType = "HousingListing", SubjectId = home.PageId });
        reviewer.SubjectDetails.Should().Contain("listingTitle=Two-bedroom flat");
        reviewer.WhatProvesIt.Should().Be(WhatProvesAHome);

        var landlord = await ReadSheetAsync(home.Owner, asked);

        landlord.Should().Be(reviewer with { SubjectDetails = null }, "the rest is about their own home");
    }

    // ── What it says about the landlord ──────────────────────────────────────────────────────

    /// <summary>
    /// Trust gives by the kind of check, and a home was checked as an organisation. So approving one put "Verified
    /// organisation" on the profile of whoever lets it, and withdrawing it took that from somebody who does run one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_check_on_a_home_changes_nothing_on_the_landlords_own_profile(bool runsAnOrganisation)
    {
        var home = await SubjectAsync(Home);

        if (runsAnOrganisation)
        {
            await DecideAsync(await AskAboutSomethingTheyRunAsync(home.Owner, "Organization"), Approve);
        }

        var before = await ProfileAsync(home.Owner);
        before.Badges.Any(badge => badge.Type == "VerifiedOrganization").Should().Be(runsAnOrganisation, "the starting point");

        var asked = await AskAsync(home);
        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), home)).State.Should().Be("Verified");
        (await ProfileAsync(home.Owner)).Should().BeEquivalentTo(before);

        await DecideAsync(asked, Withdraw);

        (await ReadAsync(SignedOut(), home)).Should().Be(NothingProven);
        (await ProfileAsync(home.Owner)).Should().BeEquivalentTo(before);
    }

    /// <summary>
    /// A paper refused as a forgery counts against whoever sent it. It stops when that home is approved after all, and
    /// another home of theirs that is in order says nothing about this one.
    /// </summary>
    [Fact]
    public async Task A_forgery_is_answered_by_the_same_home_and_by_no_other()
    {
        var refused = await SubjectAsync(Home);
        var other = await AnotherHomeAsync(refused);

        await DecideAsync(await AskAsync(refused), Refuse);
        (await RiskAsync(refused.Owner)).Should().Contain(RiskFactor.Failed_Verification);

        await DecideAsync(await AskAsync(other), Approve);
        (await RiskAsync(refused.Owner)).Should().Contain(RiskFactor.Failed_Verification);

        await DecideAsync(await AskAsync(refused), Approve);
        (await RiskAsync(refused.Owner)).Should().BeEmpty();
    }

    // ── Somebody who lets as themselves ──────────────────────────────────────────────────────

    /// <summary>They are checked as a person, and Trust may have done that already.</summary>
    [Fact]
    public async Task An_individual_whose_identity_is_verified_sends_nothing_again()
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));
        var identity = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(identity, Approve);

        (await AskAsync(subject, new { })).Should().Be(identity, "no second check is opened");

        var mark = await ReadAsync(SignedOut(), subject);
        mark.State.Should().Be("Verified");
        mark.Badge.Should().Be("Identity");
        mark.DecidedAt.Should().Be((await CheckAsync(identity)).ReviewedAt, "that is when Trust decided it");

        (await AskAsync(subject, new { })).Should().Be(identity, "asking again is not refused");
        (await ReadAsync(SignedOut(), subject)).Should().Be(mark);

        await DecideAsync(identity, Withdraw);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Revoked", "the page rests on that check");
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    /// <summary>A new passport is a second check. Their page names one of the two, and used to go with that one.</summary>
    [Fact]
    public async Task An_individual_stays_verified_while_another_identity_check_stands()
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));
        var first = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(first, Approve);
        (await AskAsync(subject, new { })).Should().Be(first);

        var second = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(second, Approve);
        await DecideAsync(first, Withdraw);

        var mark = await ReadAsync(SignedOut(), subject);
        mark.State.Should().Be("Verified");
        mark.DecidedAt.Should().Be((await CheckAsync(second)).ReviewedAt, "the page rests on the other check now");

        await DecideAsync(second, Withdraw);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Revoked");
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    /// <summary>
    /// Their page waits for one check, and an appeal gives them back another. Either says who they are (24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task An_individual_is_verified_by_whichever_identity_check_stands()
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));
        var first = await AskAboutThemselvesAsync(subject.Owner);
        await DecideAsync(first, Refuse);
        var second = await AskAsync(subject, new
        {
            evidenceMediaIds = new[] { await subject.Owner.Client.UploadIdentityPhotoAsync() },
            selfieMediaId = await subject.Owner.Client.UploadIdentityPhotoAsync()
        });
        second.Should().NotBe(first);

        await DecideAppealAsync(subject.Owner, first, "Approve");
        (await ReadAsync(SignedOut(), subject)).State.Should().Be("Verified");

        await DecideAsync(second, Refuse);
        (await ReadAsync(SignedOut(), subject)).State.Should().Be("Verified", "the first check stands");

        await DecideAsync(first, Withdraw);
        (await ReadAsync(SignedOut(), subject)).Should().Be(NothingProven);
    }

    [Fact]
    public async Task An_individual_whose_identity_is_not_verified_sends_a_selfie_with_the_ask()
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));
        var passport = await subject.Owner.Client.UploadIdentityPhotoAsync();
        var selfie = await subject.Owner.Client.UploadIdentityPhotoAsync();

        var asked = await AskAsync(subject, new
        {
            documents = new[] { new { mediaId = passport, documentType = "Passport" } },
            selfieMediaId = selfie
        });

        var check = await CheckAsync(asked);
        check.Type.Should().Be(VerificationType.Identity);
        check.SelfieStorageKey.Should().Be(MediaFileReference.To(selfie));

        var sent = check.Documents.Single();
        sent.MediaId.Should().Be(passport);
        sent.DocumentType.Should().Be(VerificationDocumentType.Passport, "the reviewer is told what they said it is");

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Pending");

        await DecideAsync(asked, Approve);

        var mark = await ReadAsync(SignedOut(), subject);
        mark.State.Should().Be("Verified");
        mark.Badge.Should().Be("Identity");
    }

    /// <summary>
    /// The page takes a selfie, so it takes a better one as well, whichever form the check was opened with.
    /// </summary>
    [Theory]
    [InlineData("this page")]
    [InlineData("the Trust Centre")]
    public async Task An_individual_sends_a_reviewer_a_better_selfie_from_this_page(string openedOn)
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));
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
        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Pending");

        (await subject.Owner.Client.PostAsJsonAsync(subject.Ask, new { selfieMediaId = better }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "nobody is waiting for it any more");

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), subject)).State.Should().Be("Verified");
    }

    [Fact]
    public async Task A_selfie_that_somebody_else_uploaded_is_refused()
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));
        var stranger = await MemberAsync();

        var refusal = await subject.Owner.Client.PostAsJsonAsync(subject.Ask, new
        {
            evidenceMediaIds = new[] { await subject.Owner.Client.UploadIdentityPhotoAsync() },
            selfieMediaId = await stranger.Client.UploadIdentityPhotoAsync()
        });

        refusal.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refusal.Content.ReadAsStringAsync()).Should().Contain("We could not find one of the files you added");
        (await ReadAsync(subject.Owner, subject)).Should().Be(NothingProven);
    }

    /// <summary>
    /// The page was waiting for that very check, so it cannot be told apart from one that is still open by its number.
    /// </summary>
    [Fact]
    public async Task An_identity_approval_nobody_heard_is_repaired_by_asking_again()
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));
        var identity = await AskAboutThemselvesAsync(subject.Owner);
        (await AskAsync(subject)).Should().Be(identity);
        await DecideUnheardAsync(identity);

        (await ReadAsync(subject.Owner, subject)).State.Should().Be("Pending");

        (await AskAsync(subject, new { })).Should().Be(identity);

        (await ReadAsync(SignedOut(), subject)).State.Should().Be("Verified");
    }

    /// <summary>
    /// Asked without a selfie, it is refused and says so. While an identity check of theirs is open, the ask joins that
    /// one instead of opening a second.
    /// </summary>
    [Fact]
    public async Task An_individual_landlord_is_verified_by_their_own_identity_check()
    {
        var subject = await SubjectAsync(Landlord, nameof(LandlordKind.Individual));

        var alone = await subject.Owner.Client.PostAsJsonAsync(subject.Ask, await EvidenceAsync(subject.Owner));
        alone.IsSuccessStatusCode.Should().BeFalse();
        (await alone.Content.ReadAsStringAsync()).Should().Contain("selfie");
        (await ReadAsync(subject.Owner, subject)).Should().Be(NothingProven, "a refused ask changes nothing");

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

        var mark = await ReadAsync(SignedOut(), subject);
        mark.State.Should().Be("Verified");
        mark.Badge.Should().Be("Identity");
    }

    // ── Asking and reading ───────────────────────────────────────────────────────────────────

    /// <summary>Something Trust can be asked about: where to ask, where to read the answer, and who may ask.</summary>
    private sealed record Subject(Person Owner, string Ask, string Page, string LandlordPage)
    {
        public Guid PageId => Guid.Parse(Page[(Page.LastIndexOf('/') + 1)..]);

        /// <summary>What proves it. A home has to say which paper it is, and a landlord does not.</summary>
        public object Proof(Guid document) =>
            Page == LandlordPage ? Evidence(document) : Papers((document, "TitleDeed"));
    }

    private CheckedPage PageOf(Subject subject) => new(
        subject.PageId,
        subject.Owner,
        document => subject.Owner.Client.PostAsJsonAsync(subject.Ask, subject.Proof(document)),
        async () => (await ReadAsync(SignedOut(), subject)).IsVerified);

    private static async Task<object> ProofAsync(Subject subject) =>
        subject.Proof(await subject.Owner.Client.UploadIdentityPhotoAsync());

    private static async Task<Guid> AskAsync(Subject subject) => await AskAsync(subject, await ProofAsync(subject));

    private static async Task<Guid> AskAsync(Subject subject, object sent) =>
        await IdentityApiClient.ReadDataAsync<Guid>(await subject.Owner.Client.PostAsJsonAsync(subject.Ask, sent));

    private static async Task<Mark> ReadAsync(Person reader, Subject subject) =>
        (await IdentityApiClient.ReadDataAsync<Page>(await reader.Client.GetAsync(subject.Page))).Trust;

    /// <summary>What counts against somebody, worked out the way the hourly sweep does it.</summary>
    private async Task<IReadOnlyCollection<RiskFactor>> RiskAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var member = UserId.From(person.Id);

        (await services.GetRequiredService<MemberRiskAssessor>().ReassessAsync(member, CancellationToken.None))
            .Should().BeTrue();

        return (await services.GetRequiredService<ITrustProfileRepository>().GetByUserAsync(member))!.Risk.Factors;
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private async Task<Subject> SubjectAsync(string kind, string landlordKind = nameof(LandlordKind.EstateAgent))
    {
        var owner = await MemberAsync();
        var landlord = await IdentityApiClient.ReadDataAsync<Identified>(await owner.Client.PostAsJsonAsync(
            $"{Root}/landlords", new { displayName = "Harbour Lettings", kind = landlordKind, countryCode = "MU" }));
        var page = $"{Root}/landlords/{landlord.Id}";

        if (kind == Landlord)
        {
            return new Subject(owner, $"{Root}/landlords/me/verification", page, page);
        }

        return await HomeAsync(owner, page, landlord.Id);
    }

    private async Task<Subject> AnotherHomeAsync(Subject home) =>
        await HomeAsync(home.Owner, home.LandlordPage, (home with { Page = home.LandlordPage }).PageId);

    private async Task<Subject> HomeAsync(Person owner, string landlordPage, Guid landlordId)
    {
        var home = $"{Root}/listings/{await PublishAsync(owner, landlordId)}";

        return new Subject(owner, $"{home}/verification", home, landlordPage);
    }

    /// <summary>A published home, written directly: the create route's body is not what this suite is about.</summary>
    private async Task<Guid> PublishAsync(Person owner, Guid landlordId)
    {
        var now = DateTimeOffset.UtcNow;
        var title = $"Two-bedroom flat {Guid.NewGuid():N}";

        var listing = HousingListing.Draft(
            HousingListingId.New(),
            LandlordProfileId.From(landlordId),
            UserId.From(owner.Id),
            HousingTitle.Create(title).Value,
            HousingSlug.Create(title),
            HousingDescription.Create("A home seeded for the verification tests.").Value,
            "apartment",
            HousingPrice.Create(15_000m, "MUR", RentPeriod.PerMonth, null).Value,
            HousingCapacity.Create(2, 1m, maximumOccupants: 3).Value,
            HousingAvailability.Create(totalUnits: 1).Value,
            HousingLocationContext.Create("MU", cityName: "Rose Hill").Value,
            PropertyAddress.Undisclosed,
            StayPolicy.Create(
                acceptsShortStay: false, acceptsLongStay: true, isSharedAccommodation: false).Value,
            now).Value;

        listing.AttachMedia(Guid.NewGuid(), HousingMediaRole.Cover, null, now).IsSuccess.Should().BeTrue();
        listing.Publish(now).IsSuccess.Should().BeTrue();

        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        context.Add(listing);
        await context.SaveChangesAsync();

        return listing.Id.Value;
    }

    // ── Wire shapes, re-declared by hand ─────────────────────────────────────────────────────

    private sealed record Identified
    {
        public Guid Id { get; init; }
    }

    private sealed record Case
    {
        public Guid VerificationId { get; init; }
    }

    private sealed record Page
    {
        public required Mark Trust { get; init; }
    }

    private sealed record Mark
    {
        public required string State { get; init; }

        public bool IsVerified { get; init; }

        public string? Badge { get; init; }

        public DateTimeOffset? DecidedAt { get; init; }
    }
}
