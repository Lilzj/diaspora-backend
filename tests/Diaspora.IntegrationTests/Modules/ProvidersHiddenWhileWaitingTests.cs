using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Providers.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Infrastructure.Hosting;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Somebody who asks for their account to be deleted is told it is hidden straight away. A business only they run
/// goes with the account thirty days later, so nobody finds it from the moment they ask (23 Dec 2026). One with
/// somebody else on its team is theirs to go on with.
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class ProvidersHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/providers";

    private static readonly TestStreet Street = new(-4.6235, 55.4583);

    public ProvidersHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_business_only_they_run_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var owner = await MemberAsync();
        var reader = await MemberAsync();

        var inTheCountry = await InCountryAsync(reader.Client, Country, "providers");

        var words = Words("bakery");
        var business = await BusinessAsync(owner, words, Street);
        var address = await SlugAsync(reader.Client, $"{Root}/{business}");
        var guide = await GuideToAsync(reader, business);
        var picture = await PictureAsync(owner);
        await PostAsync(owner, $"{Root}/{business}/photos", new { mediaId = picture });

        await HiddenWhileWaitingAsync(owner, new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Lists(reader.Client, $"{Root}?query={words}", business),
            ["the number the search found"] = async () =>
                (await GetAsync(reader.Client, $"{Root}?query={words}&includeTotalCount=true"))
                .GetProperty("totalCount").GetInt32(),
            ["the search around a point"] = Lists(reader.Client, $"{Root}?{Street.Near}", business),
            ["the map"] = Lists(
                reader.Client, $"/api/v1/location/nearby?{Street.Near}&resourceTypes=providers", business),
            ["the number in the country"] = Above(
                inTheCountry, () => InCountryAsync(reader.Client, Country, "providers")),
            ["the business"] = Opens(reader.Client, $"{Root}/{business}"),
            ["the business by its address"] = Opens(reader.Client, $"{Root}/slug/{address}"),
            ["what customers wrote"] = Opens(reader.Client, $"{Root}/{business}/reviews"),
            ["what there is to know about its picture"] = Opens(reader.Client, $"/api/v1/media/{picture}"),
            ["a guide that sends people there"] = Says(reader.Client, $"/api/v1/guides/{guide}", words)
        });
    }

    /// <summary>
    /// The number beside a category is counted by a sweep. It leaves a business out as soon as the next one runs,
    /// and counts it again as soon as its owner is back.
    /// </summary>
    [Fact]
    public async Task The_number_beside_a_category_follows_with_the_next_sweep()
    {
        var owner = await MemberAsync();
        var reader = await MemberAsync();

        var before = await SweptAsync(reader);
        await BusinessAsync(owner, Words("grill"), Street);

        await HiddenWhileWaitingAsync(owner, new Dictionary<string, Func<Task<int>>>
        {
            ["the number beside the category"] = Above(before, () => SweptAsync(reader))
        });
    }

    /// <summary>The erasure leaves it to the other owner.</summary>
    [Fact]
    public async Task A_business_that_somebody_else_helps_run_stays()
    {
        var owner = await MemberAsync();
        var partner = await MemberAsync();
        var reader = await MemberAsync();

        var words = Words("cafe");
        var business = await BusinessAsync(owner, words, Street);

        await Factory.ReadAsync(async db =>
        {
            var team = await db.Set<Provider>()
                .Include(provider => provider.Members)
                .SingleAsync(provider => provider.Id == ProviderId.From(business));

            team.AddMember(
                    ProviderMembershipId.New(),
                    UserId.From(partner.Id),
                    ProviderRole.Owner,
                    DateTimeOffset.UtcNow,
                    UserId.From(owner.Id))
                .IsSuccess.Should().BeTrue();

            return await db.SaveChangesAsync();
        });

        await AskToBeDeletedAsync(owner);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Lists(reader.Client, $"{Root}?query={words}", business),
            ["the business"] = Opens(reader.Client, $"{Root}/{business}")
        }, 1)).Should().BeEmpty("somebody is still there to answer");
    }

    [Fact]
    public async Task Staff_still_open_the_business()
    {
        var owner = await MemberAsync();
        var staff = await StaffAsync();

        var business = await BusinessAsync(owner, Words("garage"), Street);

        await AskToBeDeletedAsync(owner);

        (await Opens(staff.Client, $"{Root}/{business}")()).Should().Be(1);
    }

    /// <summary>
    /// A link that says more than "not found" would tell a stranger that somebody is leaving, and nobody would
    /// answer a question asked there.
    /// </summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_something_that_was_never_there()
    {
        var owner = await MemberAsync();
        var reader = await MemberAsync();

        var business = await BusinessAsync(owner, Words("tailor"), Street);

        await AskToBeDeletedAsync(owner);

        await AnswersAsForNothingAsync(reader.Client, Root + "/{0}", business);
        await AnswersAsForNothingAsync(reader.Client, Root + "/{0}/reviews", business);

        (await reader.Client.PostAsJsonAsync(
                $"{Root}/{business}/reviews", new { rating = 5, body = "Lovely people." }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await reader.Client.PostAsJsonAsync(
                $"/api/v1/community/content/provider/{business}/comments", new { body = "Are you open?" }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await reader.Client.PutAsJsonAsync($"{Root}/{business}/bookmark", new { }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>A guide of somebody else's that names the business.</summary>
    private static async Task<Guid> GuideToAsync(WaitingTestMember author, Guid business)
    {
        var guide = await GuideAsync(author, "Where to eat in the evening");

        await DataAsync(await author.Client.PutAsJsonAsync(
            $"/api/v1/guides/{guide}/providers",
            new { references = new[] { new { providerId = business, role = "Good bread" } } },
            JsonOptions));

        return guide;
    }

    private async Task<int> SweptAsync(WaitingTestMember reader)
    {
        await Factory.Services.GetServices<IHostedService>().OfType<ProviderSweeper>().Single().SweepAsync();

        return (await GetAsync(reader.Client, $"{Root}/categories")).EnumerateArray()
            .Single(category => category.GetProperty("slug").GetString() == "restaurants")
            .GetProperty("providerCount").GetInt32();
    }
}
