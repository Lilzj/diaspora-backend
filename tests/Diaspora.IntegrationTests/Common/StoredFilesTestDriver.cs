using System.Net.Http.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Grants;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Files a member puts on something of their own, and that its row names by their identifiers (23 Dec 2026): for the
/// suites that ask what becomes of them, on either database.
/// </summary>
internal static class StoredFilesTestDriver
{
    /// <summary>
    /// One file of every kind that nothing used to claim, and what holds it now: a check, a seller's and a landlord's
    /// page, a poll, a grant application, a business, and a fundraiser with an update on it.
    /// </summary>
    public static async Task<Dictionary<Guid, (MediaOwnerType Kind, Guid Id)>> StoreOneOfEachAsync(
        this CustomWebApplicationFactory factory, ListingPerson owner)
    {
        var (passport, selfie) = (await owner.PictureAsync(), await owner.PictureAsync());
        var (logo, banner) = (await owner.PictureAsync(), await owner.PictureAsync());
        var (sign, market) = (await owner.PictureAsync(), await owner.PictureAsync());
        var (budget, hygiene) = (await owner.PictureAsync(), await owner.PictureAsync());
        var (roof, yard, beams) = (await owner.PictureAsync(), await owner.PictureAsync(), await owner.PictureAsync());

        var check = await owner.CheckAsync(passport, selfie);
        var seller = await owner.SellerAsync("Ama's Attic");
        await DataAsync(await owner.EditSellerAsync("Ama's Attic", logo, banner));
        var fundraiser = await owner.FundraiserAsync(roof, [yard]);

        // In capitals it names the same file.
        await DataAsync(await owner.EditFundraiserAsync(
            fundraiser, new { gallery = new[] { yard.ToString().ToUpperInvariant() } }));

        return new()
        {
            [passport] = (MediaOwnerType.Verification, check),
            [selfie] = (MediaOwnerType.Verification, check),
            [logo] = (MediaOwnerType.SellerProfile, seller),
            [banner] = (MediaOwnerType.SellerProfile, seller),
            [sign] = (MediaOwnerType.LandlordProfile, await owner.LandlordAsync("Ama Lets", logo: sign)),
            [market] = (MediaOwnerType.CommunityUpdate, await owner.PollAsync(market)),
            [budget] = (MediaOwnerType.GrantApplication, await factory.ApplicationAsync(owner, budget)),
            [hygiene] = (MediaOwnerType.Provider, await factory.LicensedBusinessAsync(owner, hygiene)),
            [roof] = (MediaOwnerType.Fundraiser, fundraiser),
            [yard] = (MediaOwnerType.Fundraiser, fundraiser),
            [beams] = (MediaOwnerType.FundraiserUpdate, await owner.FundraiserUpdateAsync(fundraiser, beams))
        };
    }

    public static Task<Guid> PictureAsync(this ListingPerson person) => person.Client.UploadAsync();

    /// <summary>Saves a seller's page with this name and these pictures. The answer may be a refusal.</summary>
    public static Task<HttpResponseMessage> EditSellerAsync(
        this ListingPerson seller, string name, Guid? logo, Guid? banner) =>
        seller.Client.PutAsJsonAsync(
            $"{Marketplace}/sellers/me",
            new
            {
                displayName = name,
                kind = "Individual",
                countryCode = "MU",
                contactPreference = "Any",
                logoMediaId = logo,
                bannerMediaId = banner
            },
            JsonOptions);

    /// <summary>Posts a poll with a picture on each of its first options. The answer may be a refusal.</summary>
    public static Task<HttpResponseMessage> PostPollAsync(this ListingPerson author, params Guid[] pictures) =>
        author.PostAsync("/api/v1/community/posts", new
        {
            body = "Where shall we meet on Saturday?",
            category = "Community",
            poll = new
            {
                question = "Where shall we meet on Saturday?",
                options = pictures
                    .Select((picture, index) => new { label = $"Place {index + 1}", imageMediaId = (Guid?)picture })
                    .Append(new { label = "Somewhere else", imageMediaId = (Guid?)null })
            }
        });

    public static async Task<Guid> PollAsync(this ListingPerson author, params Guid[] pictures) =>
        (await DataAsync(await author.PostPollAsync(pictures))).GetProperty("postId").GetGuid();

    private static async Task<Guid> CheckAsync(this ListingPerson member, Guid document, Guid selfie) =>
        (await DataAsync(await member.PostAsync("/api/v1/trust/verifications/identity", new
        {
            documentType = "Passport",
            issueCountry = "NG",
            documentReference = MediaFileReference.To(document),
            selfieReference = MediaFileReference.To(selfie)
        }))).GetProperty("verificationId").GetGuid();

    /// <summary>
    /// A draft for the seeded grant. Straight to its table: what an applicant has to have done first is not what these
    /// suites are about.
    /// </summary>
    private static async Task<Guid> ApplicationAsync(
        this CustomWebApplicationFactory factory, ListingPerson applicant, Guid attached)
    {
        await factory.DrainOutboxAsync();

        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await factory.ChangeAsync(async db =>
        {
            var creator = await db.Set<CreatorProfile>().SingleAsync(profile => profile.UserId == applicant.Id);
            var grant = await db.Set<CommunityGrant>().SingleAsync(row => row.Key == "community-project-fund");
            var draft = GrantApplication.Start(GrantApplicationId.From(id), grant.Id, creator.Id, applicant.Id, now);

            draft.SaveAnswers(grant, null, null, [attached.ToString()], null, now).IsSuccess.Should().BeTrue();
            db.Add(draft);
        });

        return id;
    }

    /// <summary>A business with one licence. Through the aggregate, because no route writes a licence yet.</summary>
    private static async Task<Guid> LicensedBusinessAsync(
        this CustomWebApplicationFactory factory, ListingPerson owner, Guid evidence)
    {
        var id = (await DataAsync(await owner.PostAsync("/api/v1/providers", new
        {
            name = $"Ama's Kitchen {Guid.NewGuid():N}",
            providerType = "Business",
            category = "Restaurants",
            description = "Home cooking, delivered.",
            cityName = "London",
            countryCode = "GB",
            phone = "+447700900456"
        }))).GetProperty("providerId").GetGuid();

        await factory.ChangeAsync(async db =>
        {
            var business = await db.Set<Provider>().AsSplitQuery().SingleAsync(row => row.Id == ProviderId.From(id));
            var licence = ProviderCertification.Create(
                ProviderCertificationId.New(), "Food hygiene", "The council", evidenceMediaId: MediaId.From(evidence));

            business.AddCertification(licence.Value).IsSuccess.Should().BeTrue();
        });

        return id;
    }
}
