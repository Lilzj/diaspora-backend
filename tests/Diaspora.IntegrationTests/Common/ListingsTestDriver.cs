using System.Globalization;
using System.Linq.Expressions;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>A member with a client of their own, so that one test can be several people at once.</summary>
public sealed record ListingPerson(Guid Id, string Name, HttpClient Client);

/// <summary>One message in a member's inbox: its words, and what became of it.</summary>
public sealed record MemberNotice(
    Guid Id, string TemplateKey, string Title, string Body, string? Route, bool IsWaiting, bool IsCalledOff);

/// <summary>Where one uploaded file is kept.</summary>
public sealed record StoredFile(string Provider, string Container, StorageKey Key);

/// <summary>
/// Homes and things for sale, and what people do about them, made over HTTP the way a member makes them
/// (22 Dec 2026, PR 5b).
/// <para>
/// Shared by the tests of what ends between two people and of the two modules' erasures, on both databases. What a
/// member can say is said here in words that no other row has, so a test can ask whether they are left anywhere.
/// </para>
/// </summary>
public static class ListingsTestDriver
{
    public const string Housing = "/api/v1/housing";
    public const string Marketplace = "/api/v1/marketplace";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public static ListingPerson Person(this WebApplicationFactory<Api.Program> factory, AuthenticationResponse auth)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(auth);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new ListingPerson(auth.User.Id, auth.User.FullName, client);
    }

    // ── Homes ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A landlord with everything on the profile that reaches whoever runs it.</summary>
    public static async Task<Guid> LandlordAsync(
        this ListingPerson person, string name, string kind = "Individual", Guid? logo = null)
    {
        ArgumentNullException.ThrowIfNull(person);

        return (await DataAsync(await person.Client.PostAsJsonAsync($"{Housing}/landlords", new
        {
            displayName = name,
            kind,
            countryCode = "MU",
            legalName = "Ama Mensah",
            registrationNumber = "MU-123456",
            phoneNumber = "+23052501234",
            email = "ama@example.com",
            websiteUrl = "https://example.com/ama",
            showContactPublicly = true,
            bio = $"{name}: I live next door and speak Kreol.",
            logoMediaId = logo
        }, JsonOptions))).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// A home on the market, with one photo, an exact address and a pin. A test that asks where the address went has
    /// a street and a pin of its own: the usual ones are on every other test's homes.
    /// </summary>
    public static async Task<Guid> HomeAsync(
        this ListingPerson landlord,
        string title,
        bool publish = true,
        int units = 1,
        bool viewingFirst = false,
        string street = "14 Avenue des Capucines",
        double latitude = -20.2653,
        decimal? deposit = null)
    {
        ArgumentNullException.ThrowIfNull(landlord);

        var id = (await DataAsync(await landlord.Client.PostAsJsonAsync($"{Housing}/listings", new
        {
            title,
            summary = $"{title}: two rooms and a small garden.",
            description = $"{title}. Ring Ama on 5250 1234, the blue gate behind the pharmacy.",
            accommodationTypeKey = "apartment",
            rentAmount = 15_000m,
            currencyCode = "MUR",
            rentPeriod = "PerMonth",
            depositAmount = deposit,
            bedrooms = 2,
            bathrooms = 1m,
            totalUnits = units,
            requiresViewingBeforeReservation = viewingFirst,
            countryCode = "MU",
            regionName = "Plaines Wilhems",
            cityName = "Quatre Bornes",
            addressLine1 = street,
            addressLine2 = "Flat 3",
            postalCode = "72249",
            latitude,
            longitude = 57.4791,
            houseRules = new[] { new { text = "No shoes indoors, please.", order = 1 } },
            media = new[] { new { mediaId = await UploadAsync(landlord, "Front room.png"), role = "Cover", caption = "Our front room" } }
        }, JsonOptions))).GetProperty("id").GetGuid();

        if (publish)
        {
            await DataAsync(await landlord.Client.PostAsJsonAsync($"{Housing}/listings/{id}/publish", new { }, JsonOptions));
        }

        return id;
    }

    public static async Task<Guid> AskToViewAsync(this ListingPerson seeker, Guid home)
    {
        ArgumentNullException.ThrowIfNull(seeker);

        return (await DataAsync(await seeker.Client.PostAsJsonAsync($"{Housing}/listings/{home}/viewings", new
        {
            preferredAt = DateTimeOffset.UtcNow.AddDays(3),
            message = "Could I come round on Saturday? I am on 5712 9876."
        }, JsonOptions))).GetProperty("id").GetGuid();
    }

    public static async Task AgreeAsync(this ListingPerson landlord, Guid viewing, DateTimeOffset at) =>
        await DataAsync(await landlord.PostAsync(
            $"{Housing}/viewings/{viewing}", new { action = "Schedule", scheduledFor = at, place = "The blue gate behind the pharmacy" }));

    public static async Task CancelViewingAsync(this ListingPerson person, Guid viewing, string? reason = null) =>
        await DataAsync(await person.PostAsync($"{Housing}/viewings/{viewing}", new { action = "Cancel", reason }));

    public static async Task<Guid> AskForHomeAsync(this ListingPerson seeker, Guid home, int units = 1) =>
        (await DataAsync(await seeker.PostAsync($"{Housing}/listings/{home}/reservations", new
        {
            units,
            occupants = 1,
            moveInDate = DateTimeOffset.UtcNow.AddDays(20),
            agreedRent = 14_000m,
            currencyCode = "MUR",
            rentPeriod = "PerMonth",
            message = "I start work in Ebene next month. I am on 5712 9876."
        }))).GetProperty("id").GetGuid();

    /// <summary>"Accept", "Decline", "LeaseSigned", "Occupy" or "Cancel".</summary>
    public static async Task MoveRequestAsync(
        this ListingPerson person, Guid request, string action, string? reason = null) =>
        await DataAsync(await person.PostAsync($"{Housing}/reservations/{request}", new { action, reason }));

    /// <summary>Asked for, accepted and signed, and lived in unless they have still to move.</summary>
    public static async Task<Guid> RentAsync(
        this ListingPerson seeker, ListingPerson landlord, Guid home, bool movedIn = true)
    {
        var tenancy = await seeker.AskForHomeAsync(home);

        await landlord.MoveRequestAsync(tenancy, "Accept");
        await landlord.MoveRequestAsync(tenancy, "LeaseSigned");

        if (movedIn)
        {
            await landlord.MoveRequestAsync(tenancy, "Occupy");
        }

        return tenancy;
    }

    public static async Task ReviewLandlordAsync(
        this ListingPerson tenant, Guid landlord, Guid tenancy, int rating, string body) =>
        await DataAsync(await tenant.PostAsync(
            $"{Housing}/landlords/{landlord}/reviews", new { reservationId = tenancy, rating, body }));

    public static async Task ReportHomeAsync(this ListingPerson person, Guid home, string detail) =>
        await DataAsync(await person.PostAsync($"{Housing}/listings/{home}/reports", new { reason = "Misleading", detail }));

    /// <summary>What a member says about the place around a point. Nobody sees it until a moderator has.</summary>
    public static async Task<Guid> WriteAboutPlaceAsync(this ListingPerson person, string body) =>
        (await DataAsync(await person.PostAsync($"{Housing}/area/insights", new
        {
            latitude = -20.2653,
            longitude = 57.4791,
            placeName = "Sodnac",
            countryCode = "MU",
            category = "Noise",
            label = "quiet after ten",
            body
        }))).GetProperty("id").GetGuid();

    public static async Task AgreeWithAsync(this ListingPerson person, Guid insight) =>
        await DataAsync(await person.PostAsync($"{Housing}/neighborhoods/insights/{insight}/endorse", new { endorsed = true }));

    // ── Things for sale ──────────────────────────────────────────────────────────────────────

    /// <summary>A seller with everything on the profile that reaches whoever runs it.</summary>
    public static async Task<Guid> SellerAsync(
        this ListingPerson person, string name, string kind = "Individual", Guid? logo = null)
    {
        ArgumentNullException.ThrowIfNull(person);

        var id = (await DataAsync(await person.PostAsync(
                $"{Marketplace}/sellers", new { displayName = name, kind, countryCode = "MU" })))
            .GetProperty("sellerId").GetGuid();

        await DataAsync(await person.Client.PutAsJsonAsync($"{Marketplace}/sellers/me", new
        {
            displayName = name,
            kind,
            countryCode = "MU",
            legalName = "Ama Mensah",
            registrationNumber = "MU-123456",
            bio = $"{name}: I live next door and speak Kreol.",
            phone = "+23052501234",
            email = "ama@example.com",
            website = "https://example.com/ama",
            contactPreference = "Any",
            logoMediaId = logo
        }, JsonOptions));

        return id;
    }

    /// <summary>
    /// Something for sale, with a photo of its own, a pin on the seller's street and a floor under its price.
    /// </summary>
    public static async Task<Guid> ItemAsync(
        this ListingPerson seller, string title, bool publish = true, int quantity = 1, Guid? alsoShows = null)
    {
        ArgumentNullException.ThrowIfNull(seller);

        var photo = await UploadAsync(seller, "In my garage.png");

        var id = (await DataAsync(await seller.PostAsync($"{Marketplace}/listings", new
        {
            title,
            description = $"{title}. Ring Ama on 5250 1234 before you come.",
            categoryKey = "bicycles",
            countryCode = "MU",
            listingType = "Negotiable",
            condition = "Good",
            price = 7_500m,
            currency = "MUR",
            isNegotiable = true,
            minimumOffer = 6_000m,
            quantity,
            regionName = "Plaines Wilhems",
            cityName = "Quatre Bornes",
            neighbourhood = "Sodnac",
            latitude = -20.2653,
            longitude = 57.4791,
            offersPickup = true,
            fulfillmentNotes = "The blue gate behind the pharmacy.",
            brand = "Raleigh",
            sku = "AMA-7",
            contactPreference = "Any",
            tags = new[] { "two-wheels" },
            mediaIds = alsoShows is { } other ? new[] { photo, other } : [photo]
        }))).GetProperty("listingId").GetGuid();

        if (publish)
        {
            await DataAsync(await seller.PostAsync($"{Marketplace}/listings/{id}/publish", new { activateImmediately = true }));
        }

        return id;
    }

    public static async Task<Guid> MakeOfferAsync(
        this ListingPerson buyer, Guid item, string message = "Would you take this? I am on 5712 9876.") =>
        (await DataAsync(await buyer.PostAsync(
            $"{Marketplace}/listings/{item}/offers", new { amount = 7_000m, currency = "MUR", quantity = 1, message })))
        .GetProperty("offerId").GetGuid();

    /// <summary>"Accept", "Decline" or "Withdraw". Accepting answers with the reservation it opened.</summary>
    public static async Task<JsonElement> SettleOfferAsync(
        this ListingPerson person, Guid offer, string decision, string? reason = null) =>
        await DataAsync(await person.PostAsync($"{Marketplace}/offers/{offer}/settle", new
        {
            decision,
            reason,
            collectUntil = DateTimeOffset.UtcNow.AddDays(3),
            collectionPlace = "The blue gate behind the pharmacy"
        }));

    public static async Task<Guid> ReserveItemAsync(this ListingPerson buyer, Guid item, int quantity = 1) =>
        (await DataAsync(await buyer.PostAsync($"{Marketplace}/listings/{item}/reservations", new
        {
            quantity,
            collectUntil = DateTimeOffset.UtcNow.AddDays(3),
            collectionPlace = "My door, 3 Rue des Flamboyants"
        }))).GetProperty("reservationId").GetGuid();

    /// <summary>"Acknowledge", "Complete" or "Cancel".</summary>
    public static async Task UpdateReservationAsync(
        this ListingPerson person, Guid reservation, string action, string? reason = null) =>
        await DataAsync(await person.PostAsync($"{Marketplace}/reservations/{reservation}", new { action, reason }));

    /// <summary>Reserved, acknowledged and handed over: a finished purchase.</summary>
    public static async Task<Guid> BuyItemAsync(this ListingPerson buyer, ListingPerson seller, Guid item)
    {
        var purchase = await buyer.ReserveItemAsync(item);

        await seller.UpdateReservationAsync(purchase, "Acknowledge");
        await buyer.UpdateReservationAsync(purchase, "Complete");

        return purchase;
    }

    public static async Task ReviewSellerAsync(
        this ListingPerson buyer, Guid seller, Guid purchase, int rating, string body) =>
        await DataAsync(await buyer.PostAsync(
            $"{Marketplace}/sellers/{seller}/reviews", new { reservationId = purchase, rating, body }));

    public static async Task SaveItemAsync(this ListingPerson person, Guid item, string note) =>
        await DataAsync(await person.PostAsync($"{Marketplace}/listings/{item}/save", new { note }));

    public static async Task AskAboutItemAsync(this ListingPerson person, Guid item, string message) =>
        await DataAsync(await person.PostAsync($"{Marketplace}/listings/{item}/conversation", new { message }));

    public static async Task ReportItemAsync(this ListingPerson person, Guid item, string detail) =>
        await DataAsync(await person.PostAsync($"{Marketplace}/listings/{item}/report", new { reason = "Fraud", detail }));

    // ── What reached somebody ────────────────────────────────────────────────────────────────

    /// <summary>A member's inbox, oldest first, with whether each is still waiting to be sent.</summary>
    public static Task<List<MemberNotice>> NoticesAsync(this WebApplicationFactory<Api.Program> factory, Guid member) =>
        factory.ReadAsync(async db => (await db.Set<Notification>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RecipientUserId == UserId.From(member))
                .OrderBy(row => row.CreatedAt)
                .ToListAsync())
            .Select(row => new MemberNotice(
                row.Id.Value,
                row.TemplateKey,
                row.Content.Title,
                row.Content.Body,
                row.PrimaryLink?.Route,
                row.Deliveries.Any(delivery =>
                    delivery.Channel == NotificationChannelKind.InApp
                    && delivery.Status == DeliveryStatus.Deferred
                    && delivery.DeliverAfter > DateTimeOffset.UtcNow),
                row.Deliveries.Any(delivery => delivery.ReasonCode == "CalledOff")))
            .ToList());

    /// <summary>
    /// Hands a fact to everything that listens for it, as the outbox does and without its memory of having done so:
    /// the same one twice is what a delivery whose lease ran out looks like from the other side.
    /// </summary>
    public static async Task DeliverAsync<TEvent>(this WebApplicationFactory<Api.Program> factory, TEvent fact)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(new IntegrationEventNotification<TEvent>(fact));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>
    /// Every table that holds some words anywhere in it. What an erasure answers for is not only the row it emptied:
    /// a copy may be in an index, a message or a queue.
    /// </summary>
    /// <param name="schema">One module's tables only, for a test of what that module keeps.</param>
    public static Task<List<string>> TablesHoldingAsync(
        this WebApplicationFactory<Api.Program> factory, string words, string? schema = null) =>
        factory.ReadAsync(async db =>
        {
            var names = db.GetService<ISqlGenerationHelper>();
            var holding = new List<string>();

            foreach (var table in db.Model.GetRelationalModel().Tables
                         .Where(table => schema is null || table.Schema == schema))
            {
                // Every name is the model's, never input, so composing them into the text is safe.
                var says = string.Join(
                    " OR ",
                    table.Columns.Select(column => $"CAST({names.DelimitIdentifier(column.Name)} AS TEXT) LIKE {{0}}"));
                var sql = $"SELECT CAST(COUNT(*) AS INTEGER) AS \"Value\" FROM {names.DelimitIdentifier(table.Name, table.Schema)} WHERE {says}";

                if (await db.Database.SqlQueryRaw<int>(sql, $"%{words}%").SingleAsync() > 0)
                {
                    holding.Add(table.Name);
                }
            }

            return holding;
        });

    // ── Plumbing ─────────────────────────────────────────────────────────────────────────────

    public static Task<HttpResponseMessage> PostAsync(this ListingPerson person, string path, object body)
    {
        ArgumentNullException.ThrowIfNull(person);

        return person.Client.PostAsJsonAsync(path, body, JsonOptions);
    }

    public static async Task<JsonElement> GetAsync(this ListingPerson person, string path)
    {
        ArgumentNullException.ThrowIfNull(person);

        return await DataAsync(await person.Client.GetAsync(path));
    }

    /// <summary>A real picture in the store, so a test can ask whether it is still there.</summary>
    public static async Task<Guid> UploadAsync(ListingPerson person, string fileName)
    {
        ArgumentNullException.ThrowIfNull(person);

        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        form.Add(new StringContent("image"), "kind");

        return (await DataAsync(await person.Client.PostAsync("/api/v1/media/uploads/direct", form)))
            .GetProperty("mediaId").GetGuid();
    }

    /// <summary>Where some uploads are kept. Read before an erasure, because afterwards no row says.</summary>
    public static Task<IReadOnlyList<StoredFile>> FilesAsync(
        this WebApplicationFactory<Api.Program> factory, params Guid[] ids)
    {
        var wanted = ids.Select(MediaId.From).ToList();

        return factory.ReadAsync<IReadOnlyList<StoredFile>>(async db =>
        {
            var assets = await db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
                .Where(asset => wanted.Contains(asset.Id))
                .ToListAsync();

            assets.Should().HaveCount(ids.Length, "each of them was uploaded");

            return assets
                .Select(asset => new StoredFile(asset.Location.Provider, asset.Location.Container, asset.Location.Key))
                .ToList();
        });
    }

    /// <summary>How many of them are still in the store.</summary>
    public static async Task<int> StoredAsync(
        this WebApplicationFactory<Api.Program> factory, IReadOnlyList<StoredFile> files)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(files);

        var stores = factory.Services.GetRequiredService<StorageProviderRegistry>();
        var found = 0;

        foreach (var file in files)
        {
            found += await stores.Resolve(file.Provider).Value.ExistsAsync(file.Container, file.Key) ? 1 : 0;
        }

        return found;
    }

    /// <summary>A seven-day boost somebody paid for, in force. Straight to the table: buying one is not what this is about.</summary>
    public static async Task<Guid> BoostAsync(
        this WebApplicationFactory<Api.Program> factory, MonetizationSubjectType kind, Guid subject, Guid buyer)
    {
        var now = DateTimeOffset.UtcNow;
        var placement = Placement.Purchase(
            PlacementId.New(),
            SubjectReference.Create(kind, subject),
            PlacementKind.Boost,
            DateWindow.ForDays(now, 7),
            1.5m,
            buyer,
            "listing.boost.7d",
            now);
        placement.Activate(now);

        await factory.ChangeAsync(db => Task.FromResult(db.Add(placement)));

        return placement.Id.Value;
    }

    public static Task<PlacementStatus> PlacementStatusAsync(
        this WebApplicationFactory<Api.Program> factory, Guid placement) =>
        factory.ReadAsync(db => db.Set<Placement>().AsNoTracking()
            .Where(row => row.Id == PlacementId.From(placement))
            .Select(row => row.Status)
            .SingleAsync());

    /// <summary>
    /// Every field a row has something in, its own and those of what belongs to it, as text and by where it is. Read
    /// through the model and not from a list, so that a field somebody adds later is here as well. Without the keys
    /// and without what only says when a row was last written: neither is about anybody.
    /// </summary>
    public static Task<Dictionary<string, string>> FieldsAsync<TRow>(
        this WebApplicationFactory<Api.Program> factory, Expression<Func<TRow, bool>> which)
        where TRow : class =>
        factory.ReadAsync(async db =>
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            var row = await db.Set<TRow>().AsTracking().IgnoreQueryFilters().AsSplitQuery().SingleAsync(which);
            Collect(db.Entry(row), typeof(TRow).Name, fields);

            return fields;
        });

    private static void Collect(EntityEntry row, string path, Dictionary<string, string> fields)
    {
        foreach (var property in row.Properties.Where(property =>
                     !property.Metadata.IsShadowProperty()
                     && !property.Metadata.IsPrimaryKey()
                     && property.Metadata.Name is not ("Revision" or "ModifiedAt" or "ModifiedBy")))
        {
            var value = property.CurrentValue;

            // As it is stored, for what the domain wraps in a type of its own.
            if (value is not (null or Enum)
                && value.GetType().Namespace?.StartsWith("Diaspora.", StringComparison.Ordinal) == true
                && property.Metadata.GetValueConverter() is { } converter)
            {
                value = converter.ConvertToProvider(value);
            }

            if (Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } text)
            {
                fields[$"{path}.{property.Metadata.Name}"] = text;
            }
        }

        foreach (var part in row.References.Where(part => part.Metadata.TargetEntityType.IsOwned() && part.TargetEntry is not null))
        {
            Collect(part.TargetEntry!, $"{path}.{part.Metadata.Name}", fields);
        }

        foreach (var list in row.Collections.Where(list => list.Metadata.TargetEntityType.IsOwned() && list.CurrentValue is not null))
        {
            var items = list.CurrentValue!.Cast<object>().Select(item => list.FindEntry(item)!)
                .OrderBy(item => string.Join('|', item.Properties.Where(key => key.Metadata.IsPrimaryKey()).Select(key => key.CurrentValue)),
                    StringComparer.Ordinal)
                .ToList();

            for (var index = 0; index < items.Count; index++)
            {
                Collect(items[index], $"{path}.{list.Metadata.Name}[{index}]", fields);
            }
        }
    }

    /// <summary>Changes rows in a scope of its own and saves, for a state no route reaches.</summary>
    public static async Task ChangeAsync(
        this WebApplicationFactory<Api.Program> factory, Func<DiasporaDbContext, Task> change)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(change);

        using var scope = factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    public static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);

        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        if (body.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
