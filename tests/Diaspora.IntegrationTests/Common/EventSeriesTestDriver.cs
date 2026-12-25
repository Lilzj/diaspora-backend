using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Diaspora.IntegrationTests.Common;

/// <summary>One date of a repeating event, as its row stands. The day and the time are the event's own.</summary>
public sealed record SeriesDateRow(
    Guid Id,
    int Number,
    DateOnly Day,
    TimeOnly Time,
    int Minutes,
    DateTimeOffset StartsAt,
    DateTimeOffset? AnswerBy,
    string Title,
    string Summary,
    string? Venue,
    int? Places,
    int Going,
    EventStatus Status,
    string? Reason)
{
    public bool IsOff => Status == EventStatus.Cancelled;
}

/// <summary>
/// A repeating event, made and changed over HTTP the way its organiser does it, and what became of its dates and of
/// the people going (24 Dec 2026).
/// <para>
/// Shared by the tests of a changed pattern on both databases. The rows are read from the database rather than from the
/// API, because what these tests ask is whether anybody was moved, and the page of dates is one of the things under test.
/// </para>
/// </summary>
public static class EventSeriesTestDriver
{
    public const string Events = "/api/v1/community-life/events";
    public const string Series = $"{Events}/series";
    public const string London = "Europe/London";

    /// <summary>The notices about a date that somebody going to it can be sent when it changes.</summary>
    private static readonly List<string> ChangeNotices = ["events.cancelled", "events.rescheduled", "events.updated"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // ── What an organiser sends ─────────────────────────────────────────────────────────────────

    /// <summary>A rule by the week. With no count it never ends.</summary>
    public static object Weekly(int every, int? count, params DayOfWeek[] on) => new
    {
        frequency = "Weekly",
        interval = every,
        byWeekday = on.Select(day => day == DayOfWeek.Sunday ? 7 : (int)day).ToArray(),
        endKind = count is null ? "Never" : "AfterCount",
        count
    };

    public static object Daily => new { frequency = "Daily", interval = 1, endKind = "Never" };

    /// <summary>A published repeating event with this pattern, at seven in the evening unless the test says otherwise.</summary>
    public static async Task<Guid> SeriesAsync(
        this ListingPerson organiser,
        DateOnly first,
        object recurrence,
        string time = "19:00:00",
        string zone = London,
        int? capacity = null)
    {
        ArgumentNullException.ThrowIfNull(organiser);

        var data = await ReadAsync(await organiser.Client.PostAsJsonAsync(Series, new
        {
            title = $"Choir practice {Guid.NewGuid():N}",
            summary = "A repeating event for the tests of its pattern.",
            categoryKey = "community-meeting",
            startDate = first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            startTime = time,
            durationMinutes = 120,
            timeZoneId = zone,
            recurrence,
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            capacity,
            publish = true
        }, JsonOptions));

        return data.GetProperty("seriesId").GetGuid();
    }

    /// <summary>Saves the series, and answers what the server says it is now.</summary>
    public static async Task<JsonElement> SaveSeriesAsync(this ListingPerson organiser, Guid series, object change) =>
        await ReadAsync(await organiser.TrySaveSeriesAsync(series, change));

    public static Task<HttpResponseMessage> TrySaveSeriesAsync(this ListingPerson organiser, Guid series, object change)
    {
        ArgumentNullException.ThrowIfNull(organiser);

        return organiser.Client.PutAsJsonAsync($"{Series}/{series}", change, JsonOptions);
    }

    /// <summary>No further dates until it is announced again. The ones there are stay.</summary>
    public static async Task PauseAsync(this ListingPerson organiser, Guid series)
    {
        ArgumentNullException.ThrowIfNull(organiser);

        await ReadAsync(await organiser.Client.DeleteAsync($"{Series}/{series}?pauseOnly=true"));
    }

    public static async Task AnnounceAsync(this ListingPerson organiser, Guid series)
    {
        ArgumentNullException.ThrowIfNull(organiser);

        await ReadAsync(await organiser.Client.PostAsync($"{Series}/{series}/publish", content: null));
    }

    /// <summary>One date moved or called off on its own, from the page of its series.</summary>
    public static async Task SaveDateAsync(this ListingPerson organiser, Guid date, object change)
    {
        ArgumentNullException.ThrowIfNull(organiser);

        await ReadAsync(await organiser.Client.PutAsJsonAsync($"{Events}/occurrences/{date}", change, JsonOptions));
    }

    /// <summary>One date changed as an event of its own: its words, its places, its hall or its time.</summary>
    public static async Task SaveEventAsync(this ListingPerson organiser, HttpMethod method, string address, object change)
    {
        ArgumentNullException.ThrowIfNull(organiser);

        using var request = new HttpRequestMessage(method, $"{Events}/{address}")
        {
            Content = JsonContent.Create(change, options: JsonOptions)
        };

        await ReadAsync(await organiser.Client.SendAsync(request));
    }

    /// <summary>Says somebody is coming, with how many people, themselves included.</summary>
    public static async Task AnswerAsync(this ListingPerson person, Guid date, string status = "Going", int party = 1)
    {
        ArgumentNullException.ThrowIfNull(person);

        await ReadAsync(await person.Client.PutAsJsonAsync($"{Events}/{date}/rsvp", new { status, partySize = party }, JsonOptions));
    }

    public static async Task WithdrawAsync(this ListingPerson person, Guid date)
    {
        ArgumentNullException.ThrowIfNull(person);

        await ReadAsync(await person.Client.DeleteAsync($"{Events}/{date}/rsvp"));
    }

    /// <summary>Every date the API serves for the series, read a small page at a time.</summary>
    public static async Task<List<(Guid Id, DateTimeOffset StartsAt)>> PagedDatesAsync(this ListingPerson reader, Guid series, int limit)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var served = new List<(Guid, DateTimeOffset)>();
        string? cursor = null;

        for (var page = 0; page < 200; page++)
        {
            var data = await ReadAsync(await reader.Client.GetAsync(
                $"{Series}/{series}/occurrences?includePast=true&limit={limit}"
                + (cursor is null ? string.Empty : $"&cursor={Uri.EscapeDataString(cursor)}")));

            served.AddRange(data.GetProperty("items").EnumerateArray().Select(item =>
                (item.GetProperty("occurrenceId").GetGuid(), item.GetProperty("startsAt").GetDateTimeOffset())));

            if (!data.GetProperty("hasMore").GetBoolean())
            {
                return served;
            }

            cursor = data.GetProperty("nextCursor").GetString();
        }

        throw new InvalidOperationException("The page of dates never came to an end.");
    }

    // ── What became of it ───────────────────────────────────────────────────────────────────────

    /// <summary>Every date the series has a row for, called off ones included, by the time it starts.</summary>
    public static Task<List<SeriesDateRow>> DatesAsync(this WebApplicationFactory<Api.Program> factory, Guid series) =>
        factory.ReadAsync(async db =>
        {
            var id = EventSeriesId.From(series);
            var rows = await db.Set<CommunityEvent>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.SeriesId == id)
                .ToListAsync();

            return rows.Select(Read).OrderBy(row => row.StartsAt).ThenBy(row => row.Number).ToList();
        });

    /// <summary>What somebody's answer to a date says now. Null when they have none.</summary>
    public static Task<EventRsvp?> AnswerOfAsync(this WebApplicationFactory<Api.Program> factory, Guid date, Guid person) =>
        factory.ReadAsync(db => db.Set<EventRsvp>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.EventId == CommunityEventId.From(date) && row.AttendeeUserId == UserId.From(person)));

    /// <summary>What somebody was told about changes to a date, by the names of the notices.</summary>
    public static async Task<List<string>> ToldAsync(this WebApplicationFactory<Api.Program> factory, Guid date, Guid person)
    {
        await factory.DrainOutboxAsync();

        return await factory.ReadAsync(db => db.Set<Notification>().IgnoreQueryFilters().AsNoTracking()
            .Where(message => message.RecipientUserId == UserId.From(person)
                              && message.Source.SubjectId == date.ToString()
                              && ChangeNotices.Contains(message.TemplateKey))
            .Select(message => message.TemplateKey)
            .ToListAsync());
    }

    /// <summary>One pass of the job that writes further dates, which the test host runs only when it is asked to.</summary>
    public static Task WriteFurtherDatesAsync(this WebApplicationFactory<Api.Program> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        return factory.Services.GetServices<IHostedService>().OfType<CommunityLifeSeriesExpansionSweep>().Single().SweepAsync();
    }

    private static SeriesDateRow Read(CommunityEvent row)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(row.Schedule.TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(row.Schedule.StartsAt, zone).DateTime;

        return new SeriesDateRow(
            row.Id.Value,
            row.SeriesSequence ?? 0,
            DateOnly.FromDateTime(local),
            TimeOnly.FromDateTime(local),
            (int)(row.Schedule.EndsAt - row.Schedule.StartsAt).TotalMinutes,
            row.Schedule.StartsAt,
            row.Schedule.RegistrationDeadline,
            row.Title.Value,
            row.Description.Summary,
            row.Venue.Name,
            row.Capacity.Maximum,
            row.Capacity.GoingCount,
            row.Status,
            row.CancellationReason);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
