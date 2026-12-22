using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Marketplace.Contracts.V1.Responses;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a marketplace listing's page says about the check on it, and to whom — 22 Dec 2026.
/// <para>
/// A check that was refused, is still open or was taken back is between the seller and the safety team. The
/// page kept the reason to the seller and sent the state to everybody, signed in or not. A buyer is told what
/// is proven now. The seller and staff are told how the check stands, with the sentence the reviewer wrote.
/// </para>
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class ListingVerificationDisclosureTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/marketplace";
    private const string Code = "SUSPECTED_FRAUD";
    private const string Sentence = "The serial number belongs to a stolen bicycle.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>What a buyer is told of a listing nobody ever checked, and so of any check they are not told about.</summary>
    private static readonly ListingTrustResponse NeverChecked = new() { State = "None", IsVerified = false };

    public ListingVerificationDisclosureTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_refused_check_is_told_to_the_seller_and_to_no_other_reader()
    {
        var (sellerId, seller) = await MemberAsync();
        var (_, stranger) = await MemberAsync();
        var listing = await PublishAsync(seller);
        var path = $"{Root}/listings/{listing.ListingId}";

        await RefuseAsync(await OpenCheckAsync(sellerId, listing.ListingId));

        // The seller is told, so the silence below is a choice and not a refusal that never arrived.
        (await ReadAsync(seller, path)).Page.Trust
            .Should().Be(new ListingTrustResponse { State = "Rejected", IsVerified = false, Reason = Sentence });

        foreach (var reader in new[] { stranger, Factory.CreateClient() })
        {
            foreach (var page in new[] { path, $"{Root}/listings/by-slug/{listing.Slug}" })
            {
                var (seen, body) = await ReadAsync(reader, page);

                body.Should().NotContain("Rejected").And.NotContain(Code).And.NotContain(Sentence);
                seen.Trust.Should().Be(NeverChecked);
            }

            var found = await BodyAsync(await reader.PostAsJsonAsync($"{Root}/search", new { text = listing.Title }, JsonOptions));
            found.Should().Contain(listing.ListingId.ToString(), "the listing is still for sale");
            found.Should().NotContain("Rejected").And.NotContain(Code).And.NotContain(Sentence);
        }
    }

    /// <summary>Every state there is, so one added later is not told to buyers by default.</summary>
    [Fact]
    public async Task A_buyer_sees_what_is_proven_and_the_seller_and_staff_see_how_every_check_stands()
    {
        var (_, seller) = await MemberAsync();
        var (_, stranger) = await MemberAsync();
        var staff = Signed((await SignInAsRoleAsync("Moderator")).Auth.Tokens.AccessToken);
        var listing = await PublishAsync(seller);
        var path = $"{Root}/listings/{listing.ListingId}";

        foreach (var state in Enum.GetValues<ListingVerificationState>())
        {
            await ChangeAsync(listing.ListingId, row => row.ApplyVerificationDecision(
                state, Guid.NewGuid(), "Organization", Sentence, DateTimeOffset.UtcNow).IsSuccess);

            var proven = state == ListingVerificationState.Verified;
            var told = (await ReadAsync(seller, path)).Page.Trust;

            told.State.Should().Be(state.ToString());
            told.IsVerified.Should().Be(proven);
            told.Badge.Should().Be(proven ? "Organization" : null);
            told.Reason.Should().Be(proven || state == ListingVerificationState.Pending ? null : Sentence);
            (await ReadAsync(staff, path)).Page.Trust.Should().Be(told);

            foreach (var reader in new[] { stranger, Factory.CreateClient() })
            {
                (await ReadAsync(reader, path)).Page.Trust.Should().Be(proven ? told : NeverChecked);
            }
        }
    }

    // ── Reading ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The page twice over: as the contract types it, and as the bytes that were sent.</summary>
    private static async Task<(ListingResponse Page, string Body)> ReadAsync(HttpClient reader, string path)
    {
        var response = await reader.GetAsync(path);
        var body = await BodyAsync(response);

        return (await IdentityApiClient.ReadDataAsync<ListingResponse>(response), body);
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");

        return body;
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private async Task<(UserId Id, HttpClient Client)> MemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return (UserId.From(auth.User.Id), Signed(auth.Tokens.AccessToken));
    }

    private HttpClient Signed(string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    private static async Task<ListingResponse> PublishAsync(HttpClient seller)
    {
        await BodyAsync(await seller.PostAsJsonAsync(
            $"{Root}/sellers", new { displayName = "Port Louis Cycles", countryCode = "MU", kind = "Individual" }, JsonOptions));

        var created = await seller.PostAsJsonAsync($"{Root}/listings", new
        {
            title = $"Road bicycle {Guid.NewGuid():N}",
            description = "Steel frame, new tyres, rides well.",
            categoryKey = "bicycles",
            countryCode = "MU",
            listingType = "FixedPrice",
            condition = "Good",
            price = 4500,
            currency = "MUR",
            offersPickup = true,
            mediaIds = new[] { Guid.NewGuid() }
        }, JsonOptions);
        await BodyAsync(created);

        var listing = await IdentityApiClient.ReadDataAsync<ListingResponse>(created);

        await BodyAsync(await seller.PostAsJsonAsync(
            $"{Root}/listings/{listing.ListingId}/publish", new { activateImmediately = true }, JsonOptions));

        return listing;
    }

    /// <summary>
    /// Opens the case Trust decides, and files it on the listing. Not through the listing's own route, because
    /// Trust refuses what that sends: it names no document type, and this kind of check needs one.
    /// </summary>
    private async Task<Guid> OpenCheckAsync(UserId seller, Guid listingId)
    {
        using var scope = Factory.Services.CreateScope();

        var opened = await scope.ServiceProvider.GetRequiredService<ITrustVerificationSubmission>().SubmitAsync(
            new TrustVerificationSubmissionRequest
            {
                VerificationType = "Organization",
                SubmittedBy = seller.Value,
                Subject = TrustVerificationSubject.For(TrustVerificationSubjectTypes.Organization, listingId),
                Evidence = [TrustVerificationEvidence.Document(Guid.NewGuid(), "OrganizationDocument")]
            });

        opened.IsSuccess.Should().BeTrue(opened.IsFailure ? opened.Error.Code : null);

        await ChangeAsync(listingId, row => row.SubmitForVerification(
            DateTimeOffset.UtcNow, seller, opened.Value.VerificationId).IsSuccess);

        return opened.Value.VerificationId;
    }

    /// <summary>Refuses it the way a reviewer does, and lets the decision travel back to the listing.</summary>
    private async Task RefuseAsync(Guid check)
    {
        await SignInAsRoleAsync("Moderator");

        var path = $"/api/v1/trust/verifications/{check}";

        await BodyAsync(await HttpClient.PostAsJsonAsync($"{path}/assign", new { }));
        await BodyAsync(await HttpClient.PostAsJsonAsync(
            $"{path}/review", new { decision = "Reject", rejectionReason = Code, details = Sentence }));

        await Factory.DrainOutboxAsync();
    }

    private async Task ChangeAsync(Guid listingId, Func<MarketplaceListing, bool> change)
    {
        using var scope = Factory.Services.CreateScope();
        var id = MarketplaceListingId.From(listingId);

        change(await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<MarketplaceListing>().SingleAsync(row => row.Id == id)).Should().BeTrue();

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }
}
