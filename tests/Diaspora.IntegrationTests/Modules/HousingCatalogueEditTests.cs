using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Editing an entry in the accommodation-type and amenity catalogues, 22 Dec 2026.
/// <para>
/// <b>Until this date an edit answered 200 with the new values and saved nothing.</b> Both handlers
/// changed a row they had read with <c>AsNoTracking</c>, so the save had nothing to write, and the
/// answer was rendered from the copy they had just changed. Adding an entry worked, which is why the
/// routes looked finished.
/// </para>
/// <para>
/// <b>So nothing here believes the answer to a write.</b> Every test reads the entry back with a
/// request of its own. That is a new scope and a new context, and the only thing that can tell a
/// saved change from a changed copy.
/// </para>
/// <para>
/// Each test adds the entry it edits. The collection shares one database, and renaming or retiring a
/// seeded type would break the neighbours that look for it.
/// </para>
/// </summary>
[Collection(HousingCollection.Name)]
public sealed class HousingCatalogueEditTests : PooledIdentityTestBase
{
    private const string Types = "/api/v1/housing/accommodation-types";

    private const string Amenities = "/api/v1/housing/amenities";

    public HousingCatalogueEditTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Accommodation types ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_edited_accommodation_type_reads_back_as_edited()
    {
        await SignInAsRoleAsync("Admin");
        var key = NewKey("self-contain");

        var created = await PutAsync<TypeShape>(Types, new
        {
            key,
            name = "Self-contain",
            description = "One room with its own bathroom.",
            iconKey = "door",
            isShared = false,
            isTemporary = false,
            order = 9_000
        });

        await PutAsync<TypeShape>(Types, new
        {
            key,
            name = "Self-contained room",
            description = "One room with its own bathroom and kitchen.",
            iconKey = "bed",
            isShared = true,
            isTemporary = true,
            order = 9_100
        });

        (await StoredTypeAsync(key)).Should().Be(
            new TypeShape
            {
                Id = created.Id,
                Key = key,
                Name = "Self-contained room",
                Description = "One room with its own bathroom and kitchen.",
                IconKey = "bed",
                IsShared = true,
                IsTemporary = true,
                Order = 9_100,
                IsActive = true
            },
            "an edit is saved on the entry that has the key, and does not add a second one");
    }

    /// <summary>
    /// The key decides create from update, and it is compared in its stored form. An operator who
    /// types the key the way it reads must edit the entry rather than be told it is new.
    /// </summary>
    [Fact]
    public async Task An_edit_finds_its_accommodation_type_however_the_key_is_typed()
    {
        await SignInAsRoleAsync("Admin");
        var key = NewKey("boys-quarters");

        var created = await PutAsync<TypeShape>(Types, new { key, name = "Boys quarters", order = 9_000 });

        await PutAsync<TypeShape>(Types, new
        {
            key = $" {key.Replace('-', ' ').ToUpperInvariant()} ",
            name = "Boys' quarters",
            order = 9_000
        });

        var stored = await StoredTypeAsync(key);

        stored.Id.Should().Be(created.Id);
        stored.Name.Should().Be("Boys' quarters");
    }

    [Fact]
    public async Task Reordering_accommodation_types_moves_them_in_the_picker()
    {
        await SignInAsRoleAsync("Admin");
        var (riad, chalet) = (NewKey("riad"), NewKey("chalet"));

        await PutAsync<TypeShape>(Types, new { key = riad, name = "Riad", order = 9_010 });
        await PutAsync<TypeShape>(Types, new { key = chalet, name = "Chalet", order = 9_020 });

        (await PickerOrderAsync<TypeShape>(Types, riad, chalet)).Should().Equal(riad, chalet);

        await PutAsync<TypeShape>(Types, new { key = chalet, name = "Chalet", order = 9_005 });

        (await PickerOrderAsync<TypeShape>(Types, riad, chalet)).Should().Equal(
            [chalet, riad], "a lower order comes first, and the picker reads the saved one");
    }

    [Fact]
    public async Task A_retired_accommodation_type_leaves_the_picker_and_a_reinstated_one_returns()
    {
        await SignInAsRoleAsync("Admin");
        var key = NewKey("boarding-house");

        await PutAsync<TypeShape>(Types, new { key, name = "Boarding house", order = 9_000 });
        (await PickerAsync<TypeShape>(Types)).Should().Contain(type => type.Key == key);

        await PutAsync<TypeShape>(
            Types, new { key, name = "Boarding house", order = 9_000, isActive = false });

        (await PickerAsync<TypeShape>(Types)).Should().NotContain(type => type.Key == key);
        (await StoredTypeAsync(key)).IsActive.Should().BeFalse(
            "a retired type is kept, because the listings that claimed it still name it");

        await PutAsync<TypeShape>(
            Types, new { key, name = "Boarding house", order = 9_000, isActive = true });

        (await PickerAsync<TypeShape>(Types)).Should().Contain(type => type.Key == key);
    }

    /// <summary>
    /// What retiring a type is for. The listing route looks the type up by key for itself, so this
    /// also proves that the route which only reads still finds one.
    /// </summary>
    [Fact]
    public async Task A_property_can_be_listed_under_a_type_only_while_it_is_in_use()
    {
        await SignInAsRoleAsync("Admin");
        var key = NewKey("lodge");
        await PutAsync<TypeShape>(Types, new { key, name = "Lodge", order = 9_000 });

        using var landlord = await LandlordAsync();

        var accepted = await DraftAsync(landlord, key);
        accepted.StatusCode.Should().Be(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync());

        await PutAsync<TypeShape>(Types, new { key, name = "Lodge", order = 9_000, isActive = false });

        var refused = await DraftAsync(landlord, key);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("housing.accommodation-type.inactive");

        await PutAsync<TypeShape>(Types, new { key, name = "Lodge", order = 9_000, isActive = true });

        var acceptedAgain = await DraftAsync(landlord, key);
        acceptedAgain.StatusCode.Should().Be(
            HttpStatusCode.Created, await acceptedAgain.Content.ReadAsStringAsync());
    }

    // ── Amenities ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_edited_amenity_reads_back_as_edited()
    {
        await SignInAsRoleAsync("Admin");
        var key = NewKey("borehole");

        var created = await PutAsync<AmenityShape>(Amenities, new
        {
            key,
            name = "Bore hole",
            group = "Utilities",
            iconKey = "water",
            isAccessibilityFeature = false,
            isFilterable = true,
            order = 9_000
        });

        await PutAsync<AmenityShape>(Amenities, new
        {
            key,
            name = "Borehole",
            group = "Water",
            iconKey = "well",
            isAccessibilityFeature = true,
            isFilterable = false,
            order = 9_100
        });

        (await StoredAmenityAsync(key)).Should().Be(
            new AmenityShape
            {
                Id = created.Id,
                Key = key,
                Name = "Borehole",
                Group = "Water",
                IconKey = "well",
                IsAccessibilityFeature = true,
                IsFilterable = false,
                Order = 9_100,
                IsActive = true
            },
            "an edit is saved on the entry that has the key, and does not add a second one");
    }

    /// <summary>
    /// In a group of their own, because amenities are listed by group first and by order within it.
    /// </summary>
    [Fact]
    public async Task Reordering_amenities_moves_them_within_their_group()
    {
        await SignInAsRoleAsync("Admin");
        var group = NewKey("power");
        var (inverter, solar) = (NewKey("inverter"), NewKey("solar"));

        await PutAsync<AmenityShape>(Amenities, new { key = inverter, name = "Inverter", group, order = 10 });
        await PutAsync<AmenityShape>(Amenities, new { key = solar, name = "Solar panels", group, order = 20 });

        (await PickerOrderAsync<AmenityShape>(Amenities, inverter, solar)).Should().Equal(inverter, solar);

        await PutAsync<AmenityShape>(Amenities, new { key = solar, name = "Solar panels", group, order = 5 });

        (await PickerOrderAsync<AmenityShape>(Amenities, inverter, solar)).Should().Equal(
            [solar, inverter], "a lower order comes first, and the form reads the saved one");
    }

    [Fact]
    public async Task A_retired_amenity_leaves_the_form_and_a_reinstated_one_returns()
    {
        await SignInAsRoleAsync("Admin");
        var key = NewKey("fax-line");

        await PutAsync<AmenityShape>(Amenities, new { key, name = "Fax line", group = "Connectivity" });
        (await PickerAsync<AmenityShape>(Amenities)).Should().Contain(amenity => amenity.Key == key);

        await PutAsync<AmenityShape>(
            Amenities, new { key, name = "Fax line", group = "Connectivity", isActive = false });

        (await PickerAsync<AmenityShape>(Amenities)).Should().NotContain(amenity => amenity.Key == key);
        (await StoredAmenityAsync(key)).IsActive.Should().BeFalse(
            "a retired amenity is kept, because the property still has the thing");

        await PutAsync<AmenityShape>(
            Amenities, new { key, name = "Fax line", group = "Connectivity", isActive = true });

        (await PickerAsync<AmenityShape>(Amenities)).Should().Contain(amenity => amenity.Key == key);
    }

    // ── Reading and writing ─────────────────────────────────────────────────────────────────

    /// <summary>A key nobody else in the collection's database has, already in its stored form.</summary>
    private static string NewKey(string word) => $"{word}-{Guid.NewGuid().ToString("N")[..8]}";

    private async Task<T> PutAsync<T>(string path, object body)
    {
        var response = await HttpClient.PutAsJsonAsync(path, body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        return await IdentityApiClient.ReadDataAsync<T>(response);
    }

    /// <summary>The one entry with this key as staff see it, retired or not.</summary>
    private async Task<TypeShape> StoredTypeAsync(string key) =>
        (await ReadAsync<TypeShape>(HttpClient, $"{Types}?includeInactive=true"))
            .Should().ContainSingle(type => type.Key == key).Subject;

    private async Task<AmenityShape> StoredAmenityAsync(string key) =>
        (await ReadAsync<AmenityShape>(HttpClient, $"{Amenities}?includeInactive=true"))
            .Should().ContainSingle(amenity => amenity.Key == key).Subject;

    /// <summary>What somebody who is not signed in is offered, which is what a search form renders.</summary>
    private async Task<List<T>> PickerAsync<T>(string path)
    {
        using var anybody = Factory.CreateClient();

        return await ReadAsync<T>(anybody, path);
    }

    private async Task<IEnumerable<string>> PickerOrderAsync<T>(string path, params string[] keys)
        where T : IKeyed =>
        (await PickerAsync<T>(path)).Select(entry => entry.Key).Where(key => keys.Contains(key));

    private static async Task<List<T>> ReadAsync<T>(HttpClient client, string path) =>
        await IdentityApiClient.ReadDataAsync<List<T>>(await client.GetAsync(path));

    // ── A landlord with something to list ───────────────────────────────────────────────────

    /// <summary>
    /// A verified member with a landlord profile, on a client of their own so that the test keeps its
    /// administrator signed in on <see cref="IdentityTestCore{TFactory}.HttpClient"/>.
    /// </summary>
    private async Task<HttpClient> LandlordAsync()
    {
        var administrator = HttpClient.DefaultRequestHeaders.Authorization;
        var (_, member) = await RegisterVerifiedMemberAsync();
        HttpClient.DefaultRequestHeaders.Authorization = administrator;

        var landlord = Factory.CreateClient();
        new IdentityApiClient(landlord).Authenticate(member.Tokens.AccessToken);

        var registered = await landlord.PostAsJsonAsync(
            "/api/v1/housing/landlords",
            new { displayName = "Catalogue Lettings", kind = "Individual", countryCode = "MU" });

        registered.StatusCode.Should().Be(
            HttpStatusCode.Created, await registered.Content.ReadAsStringAsync());

        return landlord;
    }

    private static Task<HttpResponseMessage> DraftAsync(HttpClient landlord, string accommodationTypeKey) =>
        landlord.PostAsJsonAsync("/api/v1/housing/listings", new
        {
            title = $"A quiet lodge by the lagoon {Guid.NewGuid():N}",
            summary = "One bedroom, a small garden and the sea at the end of the lane.",
            accommodationTypeKey,
            rentAmount = 15_000m,
            currencyCode = "MUR",
            rentPeriod = "PerMonth",
            bedrooms = 1,
            bathrooms = 1m,
            countryCode = "MU",
            cityName = "Rose Hill"
        });

    // ── Wire shapes, re-declared by hand ────────────────────────────────────────────────────

    private interface IKeyed
    {
        string Key { get; }
    }

    private sealed record TypeShape : IKeyed
    {
        public Guid Id { get; init; }

        public string Key { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public string? Description { get; init; }

        public string? IconKey { get; init; }

        public bool IsShared { get; init; }

        public bool IsTemporary { get; init; }

        public int Order { get; init; }

        public bool IsActive { get; init; }
    }

    private sealed record AmenityShape : IKeyed
    {
        public Guid Id { get; init; }

        public string Key { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public string? Group { get; init; }

        public string? IconKey { get; init; }

        public bool IsAccessibilityFeature { get; init; }

        public bool IsFilterable { get; init; }

        public int Order { get; init; }

        public bool IsActive { get; init; }
    }
}
