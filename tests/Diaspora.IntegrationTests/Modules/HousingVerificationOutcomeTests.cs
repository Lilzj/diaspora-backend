using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Housing;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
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
/// </summary>
[Collection(HousingCollection.Name)]
public sealed class HousingVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Root = "/api/v1/housing";
    private const string Landlord = "landlord";
    private const string Home = "home";

    /// <summary>What a reader is told about a page nothing stands behind, whatever has been asked or decided.</summary>
    private static readonly Mark NothingProven = new() { State = "Unverified" };

    public HousingVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(Landlord, "Business")]
    [InlineData(Home, "Organization")]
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

        var again = await subject.Owner.Client.PostAsJsonAsync(subject.Ask, await EvidenceAsync(subject.Owner));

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
            subject.Owner.Client.PostAsJsonAsync(subject.Ask, Evidence(document)));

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

    /// <summary>Trust reviews people and names a case, so the case is all there is to match on.</summary>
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

    /// <summary>
    /// Somebody letting their own home is checked as a person, and that needs a selfie, which one module
    /// cannot send for another. So the ask joins the identity check the member has open.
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
    private sealed record Subject(Person Owner, string Ask, string Page, string LandlordPage);

    private static async Task<Guid> AskAsync(Subject subject) =>
        await IdentityApiClient.ReadDataAsync<Guid>(
            await subject.Owner.Client.PostAsJsonAsync(subject.Ask, await EvidenceAsync(subject.Owner)));

    private static async Task<Mark> ReadAsync(Person reader, Subject subject) =>
        (await IdentityApiClient.ReadDataAsync<Page>(await reader.Client.GetAsync(subject.Page))).Trust;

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

        var home = $"{Root}/listings/{await PublishAsync(owner, landlord.Id)}";

        return new Subject(owner, $"{home}/verification", home, page);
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
