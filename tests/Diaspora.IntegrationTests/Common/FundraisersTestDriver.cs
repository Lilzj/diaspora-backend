using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Fundraisers and their pictures, over HTTP the way a member makes them (23 Dec 2026).
/// <para>
/// A picture is named by its bare identifier, and no cover by an empty text, because that is what the app sends.
/// </para>
/// </summary>
internal static class FundraisersTestDriver
{
    private const string Fundraisers = "/api/v1/communities/campaigns";

    /// <summary>Starts a fundraiser that shows these pictures. The answer may be a refusal.</summary>
    public static Task<HttpResponseMessage> StartFundraiserAsync(
        this ListingPerson organizer, Guid? cover, Guid[]? gallery = null, Guid? organization = null) =>
        organizer.PostAsync(Fundraisers, new
        {
            title = "A roof before the rains",
            summary = "The storm took it.",
            story = "The whole story, at length.",
            category = "Emergency",
            targetAmount = 100m,
            currency = "GBP",
            deadline = DateTimeOffset.UtcNow.AddDays(90),
            beneficiaryType = "Member",
            beneficiaryName = "Kofi Boateng",
            organizationId = organization,
            countryCode = "GB",
            coverImage = cover?.ToString() ?? "",
            gallery,
            acceptedTerms = true
        });

    /// <summary>A draft, which only whoever runs it can see.</summary>
    public static async Task<Guid> DraftFundraiserAsync(
        this ListingPerson organizer, Guid? cover, Guid[]? gallery = null, Guid? organization = null) =>
        (await DataAsync(await organizer.StartFundraiserAsync(cover, gallery, organization)))
        .GetProperty("campaignId").GetGuid();

    /// <summary>One that every member can see and give to.</summary>
    public static async Task<Guid> FundraiserAsync(
        this ListingPerson organizer, Guid? cover, Guid[]? gallery = null, Guid? organization = null)
    {
        var id = await organizer.DraftFundraiserAsync(cover, gallery, organization);
        await organizer.PublishFundraiserAsync(id);

        return id;
    }

    public static async Task PublishFundraiserAsync(this ListingPerson organizer, Guid fundraiser)
    {
        await DataAsync(await organizer.PostAsync($"{Fundraisers}/{fundraiser}/submit", new { }));
        await DataAsync(await organizer.PostAsync($"{Fundraisers}/{fundraiser}/publish", new { }));
    }

    /// <summary>What somebody else, or whoever runs it, reads on its page.</summary>
    public static Task<JsonElement> ReadFundraiserAsync(this ListingPerson reader, Guid fundraiser) =>
        reader.GetAsync($"{Fundraisers}/{fundraiser}");

    /// <summary>Saves an edit. What it does not mention stays as it is. The answer may be a refusal.</summary>
    public static Task<HttpResponseMessage> EditFundraiserAsync(
        this ListingPerson organizer, Guid fundraiser, object edit) =>
        organizer.Client.PutAsJsonAsync($"{Fundraisers}/{fundraiser}", edit, JsonOptions);

    /// <summary>Tells the people who gave how it goes, with pictures. The answer may be a refusal.</summary>
    public static Task<HttpResponseMessage> PostFundraiserUpdateAsync(
        this ListingPerson organizer, Guid fundraiser, params Guid[] pictures) =>
        organizer.PostFundraiserUpdateAsync(fundraiser, pictures.Select(picture => picture.ToString()));

    /// <summary>The same, with the pictures written as the caller likes.</summary>
    public static Task<HttpResponseMessage> PostFundraiserUpdateAsync(
        this ListingPerson organizer, Guid fundraiser, IEnumerable<string> pictures) =>
        organizer.PostAsync($"{Fundraisers}/{fundraiser}/updates", new
        {
            title = "The beams are up",
            body = "The carpenter came on Tuesday.",
            mediaReferences = pictures
        });

    public static async Task<Guid> FundraiserUpdateAsync(
        this ListingPerson organizer, Guid fundraiser, params Guid[] pictures) =>
        (await DataAsync(await organizer.PostFundraiserUpdateAsync(fundraiser, pictures)))
        .GetProperty("updateId").GetGuid();

    /// <summary>
    /// Those of some pictures that somebody can open, in the order they are named: the record of each, a size of it and
    /// the file itself. Each of the three asks for itself, so one that opens in one way and not in another is a fault.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> SeenAsync(this ListingPerson person, params Guid[] pictures)
    {
        var seen = new List<Guid>();

        foreach (var picture in pictures)
        {
            var answers = new List<HttpStatusCode>();

            foreach (var part in new[] { "", "/variants/medium", "/content" })
            {
                using var answer = await person.Client.GetAsync($"/api/v1/media/{picture}{part}");
                answers.Add(answer.StatusCode);
            }

            answers.Select(answer => answer == HttpStatusCode.OK).Distinct().Should().ContainSingle(
                "a picture opens in all three ways or in none, and these said {0}", string.Join(", ", answers));

            if (answers[0] == HttpStatusCode.OK)
            {
                seen.Add(picture);
            }
        }

        return seen;
    }
}
