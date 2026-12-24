using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Providers.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Who arranges a collection, with which files, and what it shows (23 Dec 2026).
/// <para>
/// A collection holds the files of something: a business, a home, a thing for sale, a member's profile. Whoever may
/// change that thing arranges it, with files they may use themselves. It shows nobody a file that they could not open
/// by itself.
/// </para>
/// <para>
/// <b>Every refusal is compared with the answer for something that does not exist.</b> The two have to be the same
/// answer, so that being refused says nothing about what somebody else has.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class MediaCollectionAccessTests : PooledIdentityTestBase
{
    // What owns the files, as the wire says it.
    private const string Business = "provider";
    private const string Home = "housingListing";
    private const string ForSale = "marketplaceListing";
    private const string Profile = "userProfile";

    private const string Root = "/api/v1/media/collections";
    private const string Country = "MV";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public MediaCollectionAccessTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Who arranges it ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Business)]
    [InlineData(Home)]
    [InlineData(ForSale)]
    [InlineData(Profile)]
    public async Task Whoever_may_change_a_thing_arranges_its_collection_and_a_stranger_does_not(string ownerType)
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var thing = await ThingAsync(owner, ownerType);
        var (first, second, third) = (await UploadAsync(owner), await UploadAsync(owner), await UploadAsync(owner));

        // Before there is one, and after.
        var theirs = await UploadAsync(stranger);
        await ShouldNotExistForThemAsync(id => CreateAsync(stranger, ownerType, id, theirs), thing);

        var collection = await MadeAsync(owner, ownerType, thing, first, second);

        await ShouldNotArrangeAsync(stranger, ownerType, thing, collection);

        await DataAsync(await AddAsync(owner, collection, third));
        await DataAsync(await OrderAsync(owner, collection, third, second, first));
        await DataAsync(await PromoteAsync(owner, collection, second));
        await DataAsync(await RemoveAsync(owner, collection, first));

        (await PlacedAsync(collection)).Should().Equal(second, third);
    }

    /// <summary>They look at what was reported to them, and arrange nothing in a member's name.</summary>
    [Theory]
    [InlineData("Moderator")]
    [InlineData("Admin")]
    public async Task Staff_see_a_members_collection_and_do_not_arrange_it(string role)
    {
        var owner = await PersonAsync();
        var home = await ThingAsync(owner, Home);
        var file = await UploadAsync(owner);
        var collection = await MadeAsync(owner, Home, home, file);

        var (staffId, auth) = await SignInAsRoleAsync(role);
        var staff = SignedIn(staffId, auth.Tokens.AccessToken);

        await ShouldNotArrangeAsync(staff, Home, home, collection);
        (await ShownAsync(await ReadAsync(staff, collection))).Should().Equal(file);
    }

    /// <summary>An editor may make it, the owner may change what the editor made, and it is not the editor's to keep.</summary>
    [Fact]
    public async Task The_people_who_run_a_business_arrange_its_collection_whoever_made_it()
    {
        var owner = await PersonAsync();
        var editor = await PersonAsync();
        var contributor = await PersonAsync();
        var business = await ThingAsync(owner, Business);

        await ChangeTeamAsync(business, provider =>
        {
            foreach (var (person, role) in new[] { (editor, ProviderRole.Editor), (contributor, ProviderRole.Contributor) })
            {
                provider.AddMember(
                    ProviderMembershipId.New(), UserId.From(person.Id), role, DateTimeOffset.UtcNow, UserId.From(owner.Id))
                    .IsSuccess.Should().BeTrue();
            }
        });

        var (theirs, own) = (await UploadAsync(editor), await UploadAsync(owner));
        var collection = await MadeAsync(editor, Business, business, theirs);

        await DataAsync(await AddAsync(owner, collection, own));
        await DataAsync(await PromoteAsync(owner, collection, own));
        await ShouldNotArrangeAsync(contributor, Business, business, collection);

        await ChangeTeamAsync(business, provider =>
            provider.RemoveMember(UserId.From(editor.Id), UserId.From(owner.Id)).IsSuccess.Should().BeTrue());

        await ShouldNotArrangeAsync(editor, Business, business, collection);
        (await PlacedAsync(collection)).Should().Equal(own, theirs);
    }

    /// <summary>
    /// Every kind of owner there is, those of modules that say nothing of who may change them included: until a
    /// module says so, nobody arranges files for what it holds.
    /// </summary>
    [Fact]
    public async Task Nobody_arranges_files_for_what_nobody_says_they_may_change()
    {
        var person = await PersonAsync();
        var file = await UploadAsync(person);

        using var _ = new AssertionScope();

        foreach (var ownerType in Enum.GetValues<MediaOwnerType>())
        {
            var owner = ownerType is MediaOwnerType.Unassigned ? Guid.Empty : Guid.NewGuid();

            (await AnswerAsync(await CreateAsync(person, ownerType.ToString(), owner, file)))
                .Should().BeEquivalentTo(NoSuchCollection, $"{ownerType} says nothing of them");
        }
    }

    // ── With which files ────────────────────────────────────────────────────────────────────

    /// <summary>All of them or none: a request that names one they may not use leaves everything as it was.</summary>
    [Fact]
    public async Task Only_files_that_the_member_may_use_go_in()
    {
        var owner = await PersonAsync();
        var other = await PersonAsync();
        var home = await ThingAsync(owner, Home);
        var (own, theirs) = (await UploadAsync(owner), await UploadAsync(other));

        await ShouldNotExistForThemAsync(id => CreateAsync(owner, Home, home, own, id), theirs, MediaErrorCodes.AssetNotFound);
        (await Factory.ReadAsync(db => db.Set<MediaCollection>().CountAsync(row => row.Owner.Id == home)))
            .Should().Be(0);

        var collection = await MadeAsync(owner, Home, home, own);

        await ShouldNotExistForThemAsync(id => CreateAsync(owner, Home, home, id), theirs, MediaErrorCodes.AssetNotFound);
        await ShouldNotExistForThemAsync(id => AddAsync(owner, collection, id), theirs, MediaErrorCodes.AssetNotFound);

        (await PlacedAsync(collection)).Should().Equal(own);
    }

    // ── What it shows ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A photograph on a business's page is anybody's to see. One that was only put into the collection is still its
    /// uploader's own, for the people who run the business too.
    /// </summary>
    [Fact]
    public async Task A_collection_shows_nobody_a_file_that_they_could_not_open_by_itself()
    {
        var owner = await PersonAsync();
        var editor = await PersonAsync();
        var visitor = await PersonAsync();
        var business = await ThingAsync(owner, Business);

        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"/api/v1/providers/{business}/status", new { status = "Active" }, JsonOptions));
        await ChangeTeamAsync(business, provider => provider.AddMember(
            ProviderMembershipId.New(), UserId.From(editor.Id), ProviderRole.Editor, DateTimeOffset.UtcNow, UserId.From(owner.Id))
            .IsSuccess.Should().BeTrue());

        var (onItsPage, notOnIt) = (await UploadAsync(owner), await UploadAsync(owner));
        await DataAsync(await owner.Client.PostAsJsonAsync(
            $"/api/v1/providers/{business}/photos", new { mediaId = onItsPage, role = "gallery" }, JsonOptions));

        var collection = await MadeAsync(owner, Business, business, notOnIt, onItsPage);

        (await OpensAsync(owner, notOnIt, onItsPage)).Should().Equal(true, true);
        (await ShownAsync(await ReadAsync(owner, collection))).Should().Equal(notOnIt, onItsPage);

        foreach (var person in new[] { visitor, editor })
        {
            (await OpensAsync(person, notOnIt, onItsPage)).Should().Equal(false, true);
            (await ShownAsync(await ReadAsync(person, collection))).Should().Equal(onItsPage);
        }

        // What the editor is told of it when they arrange it is what they are shown when they read it.
        (await ShownAsync(await CreateAsync(editor, Business, business))).Should().Equal(onItsPage);
        (await ShownAsync(await PromoteAsync(editor, collection, onItsPage))).Should().Equal(onItsPage);
        (await PlacedAsync(collection)).Should().Equal(onItsPage, notOnIt);
    }

    /// <summary>Its name and what it belongs to are not for somebody who may see none of its files.</summary>
    [Fact]
    public async Task A_collection_that_shows_somebody_nothing_does_not_exist_for_them()
    {
        var owner = await PersonAsync();
        var visitor = await PersonAsync();
        var home = await ThingAsync(owner, Home);
        var file = await UploadAsync(owner);
        var collection = await MadeAsync(owner, Home, home, file);

        await ShouldNotExistForThemAsync(id => ReadAsync(visitor, id), collection);

        // To whoever arranges it, an empty one is an empty one.
        await DataAsync(await RemoveAsync(owner, collection, file));
        (await ShownAsync(await ReadAsync(owner, collection))).Should().BeEmpty();
        await ShouldNotExistForThemAsync(id => ReadAsync(visitor, id), collection);
    }

    // ── In which order ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whoever arranges a gallery gives the order of what it shows them. A file that was withheld or deleted, or that is
    /// another editor's own, keeps its place: they cannot name it, and it may be shown again.
    /// </summary>
    [Fact]
    public async Task A_gallery_is_put_in_the_order_of_what_it_shows_to_whoever_arranges_it()
    {
        var owner = await PersonAsync();
        var editor = await PersonAsync();
        var business = await ThingAsync(owner, Business);
        await ChangeTeamAsync(business, provider => provider.AddMember(
            ProviderMembershipId.New(), UserId.From(editor.Id), ProviderRole.Editor, DateTimeOffset.UtcNow, UserId.From(owner.Id))
            .IsSuccess.Should().BeTrue());

        var (first, second, third, theirs) =
            (await UploadAsync(owner), await UploadAsync(owner), await UploadAsync(owner), await UploadAsync(editor));
        var collection = await MadeAsync(owner, Business, business, first, second, third);
        await DataAsync(await AddAsync(editor, collection, theirs));

        // The editor's own upload is not on the page, so the owner is not shown it.
        (await ShownInOrderAsync(await OrderAsync(owner, collection, third, first, second))).Should().Equal(third, first, second);
        (await PlacedAsync(collection)).Should().Equal(third, first, second, theirs);

        await Factory.ChangeAsync(async db =>
            (await db.Set<MediaAsset>().SingleAsync(row => row.Id == MediaId.From(first))).Withhold("Reported by two members.")
                .IsSuccess.Should().BeTrue());
        (await ShownInOrderAsync(await OrderAsync(owner, collection, second, third))).Should().Equal(second, third);
        (await PlacedAsync(collection)).Should().Equal(second, first, third, theirs);

        await DataAsync(await owner.Client.DeleteAsync($"/api/v1/media/{second}"));
        (await ShownInOrderAsync(await OrderAsync(owner, collection, third))).Should().Equal(third);
        (await PlacedAsync(collection)).Should().Equal(second, first, third, theirs);
    }

    /// <summary>The files that a response shows, which it numbers without a gap where one was left out.</summary>
    private static async Task<List<Guid>> ShownInOrderAsync(HttpResponseMessage response)
    {
        var items = (await DataAsync(response)).GetProperty("items").EnumerateArray().ToList();

        items.Select(item => item.GetProperty("position").GetInt32()).Should().Equal(Enumerable.Range(0, items.Count));

        return [.. items.Select(item => item.GetProperty("mediaId").GetGuid())];
    }

    // ── What people are told ────────────────────────────────────────────────────────────────

    /// <summary>What a refusal says, without the parts that differ on every request.</summary>
    private sealed record Answer(HttpStatusCode Status, string? Code, string? Detail);

    private static readonly Answer NoSuchCollection =
        new(HttpStatusCode.NotFound, MediaErrorCodes.CollectionNotFound, "That collection does not exist.");

    private static async Task<Answer> AnswerAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return new Answer(response.StatusCode, Text("code"), Text("detail"));

        string? Text(string name) => document.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    /// <summary>What they ask of somebody else's gets the answer that an identifier of nothing gets.</summary>
    private static async Task ShouldNotExistForThemAsync(
        Func<Guid, Task<HttpResponseMessage>> ask, Guid somebodyElses, string code = MediaErrorCodes.CollectionNotFound)
    {
        var answer = await AnswerAsync(await ask(somebodyElses));

        answer.Should().Be(await AnswerAsync(await ask(Guid.NewGuid())));
        answer.Should().BeEquivalentTo(new { Status = HttpStatusCode.NotFound, Code = code });
    }

    /// <summary>Everything that changes a collection, tried by somebody who may not, with a file of their own.</summary>
    private async Task ShouldNotArrangeAsync(Person person, string ownerType, Guid thing, Guid collection)
    {
        var placed = await PlacedAsync(collection);
        var own = await UploadAsync(person);

        using (new AssertionScope())
        {
            await ShouldNotExistForThemAsync(id => CreateAsync(person, ownerType, id, own), thing);
            await ShouldNotExistForThemAsync(id => AddAsync(person, id, own), collection);
            await ShouldNotExistForThemAsync(id => OrderAsync(person, id, [.. placed.AsEnumerable().Reverse()]), collection);
            await ShouldNotExistForThemAsync(id => PromoteAsync(person, id, placed[^1]), collection);
            await ShouldNotExistForThemAsync(id => RemoveAsync(person, id, placed[0]), collection);
        }

        (await PlacedAsync(collection)).Should().Equal(placed);
    }

    // ── The routes ──────────────────────────────────────────────────────────────────────────

    private static Task<HttpResponseMessage> CreateAsync(
        Person person, string ownerType, Guid ownerId, params Guid[] mediaIds) =>
        person.Client.PostAsJsonAsync(
            Root, new { kind = "gallery", ownerType, ownerId, name = "The front room", mediaIds }, JsonOptions);

    private static Task<HttpResponseMessage> ReadAsync(Person person, Guid collection) =>
        person.Client.GetAsync($"{Root}/{collection}");

    private static Task<HttpResponseMessage> AddAsync(Person person, Guid collection, Guid mediaId) =>
        person.Client.PostAsJsonAsync($"{Root}/{collection}/items", new { mediaId }, JsonOptions);

    private static Task<HttpResponseMessage> RemoveAsync(Person person, Guid collection, Guid mediaId) =>
        person.Client.DeleteAsync($"{Root}/{collection}/items/{mediaId}");

    private static Task<HttpResponseMessage> OrderAsync(Person person, Guid collection, params Guid[] mediaIds) =>
        person.Client.PutAsJsonAsync($"{Root}/{collection}/order", new { mediaIds }, JsonOptions);

    private static Task<HttpResponseMessage> PromoteAsync(Person person, Guid collection, Guid mediaId) =>
        person.Client.PutAsync($"{Root}/{collection}/primary/{mediaId}", content: null);

    private static async Task<Guid> MadeAsync(Person person, string ownerType, Guid ownerId, params Guid[] mediaIds) =>
        (await DataAsync(await CreateAsync(person, ownerType, ownerId, mediaIds))).GetProperty("collectionId").GetGuid();

    /// <summary>The files that a response shows, in its order.</summary>
    private static async Task<List<Guid>> ShownAsync(HttpResponseMessage response) =>
        [.. (await DataAsync(response)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("mediaId").GetGuid())];

    /// <summary>Whether each file's own route shows it to them.</summary>
    private static async Task<List<bool>> OpensAsync(Person person, params Guid[] mediaIds)
    {
        var opens = new List<bool>();

        foreach (var mediaId in mediaIds)
        {
            opens.Add((await person.Client.GetAsync($"/api/v1/media/{mediaId}")).IsSuccessStatusCode);
        }

        return opens;
    }

    /// <summary>The files it holds, in their order, whoever may see them.</summary>
    private Task<List<Guid>> PlacedAsync(Guid collection) =>
        Factory.ReadAsync(async db => (await db.Set<MediaCollection>().AsNoTracking()
                .SingleAsync(row => row.Id == MediaCollectionId.From(collection)))
            .OrderedItems.Select(item => item.MediaId.Value).ToList());

    // ── People and what they have ───────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return SignedIn(auth.User.Id, auth.Tokens.AccessToken);
    }

    private Person SignedIn(Guid id, string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new Person(id, client);
    }

    /// <summary>Something of theirs that files can belong to. Nobody else sees it: none of these is published.</summary>
    private static async Task<Guid> ThingAsync(Person person, string ownerType)
    {
        const string name = "Lagoon View";
        const string cityName = "Harbour Town";

        switch (ownerType)
        {
            case Profile:
                return person.Id;

            case Business:
                return await PostAsync("/api/v1/providers", "providerId", new
                {
                    name, providerType = "Business", category = "food-restaurants", countryCode = Country, cityName,
                    phone = "+447700900456"
                });

            case Home:
                await PostAsync("/api/v1/housing/landlords", null, new { displayName = name, kind = "Individual", countryCode = Country });

                return await PostAsync("/api/v1/housing/listings", "id", new
                {
                    title = name, summary = "Two rooms by the water.", accommodationTypeKey = "apartment", rentAmount = 900,
                    currencyCode = "USD", rentPeriod = "PerMonth", bedrooms = 1, bathrooms = 1, countryCode = Country, cityName
                });

            case ForSale:
                await PostAsync("/api/v1/marketplace/sellers", null, new { displayName = name, kind = "Individual", countryCode = Country });

                return await PostAsync("/api/v1/marketplace/listings", "listingId", new
                {
                    title = "A bicycle", summary = "One owner.", description = "One owner, recently serviced.",
                    categoryKey = "bicycles", listingType = "FixedPrice", condition = "Good", price = 90, currency = "USD",
                    countryCode = Country, cityName, offersPickup = true
                });

            default:
                throw new ArgumentOutOfRangeException(nameof(ownerType), ownerType, "Nothing like that is made here.");
        }

        async Task<Guid> PostAsync(string path, string? id, object body)
        {
            var created = await DataAsync(await person.Client.PostAsJsonAsync(path, body, JsonOptions));

            return id is null ? Guid.Empty : created.GetProperty(id).GetGuid();
        }
    }

    private static async Task<Guid> UploadAsync(Person person)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");
        form.Add(new StringContent("image"), "kind");

        return (await DataAsync(await person.Client.PostAsync("/api/v1/media/uploads/direct", form)))
            .GetProperty("mediaId").GetGuid();
    }

    /// <summary>No route changes who is on a business's team yet, so the business itself is asked.</summary>
    private async Task ChangeTeamAsync(Guid business, Action<Provider> change)
    {
        using var scope = Factory.Services.CreateScope();

        change(await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<Provider>().Include(row => row.Members).SingleAsync(row => row.Id == ProviderId.From(business)));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
