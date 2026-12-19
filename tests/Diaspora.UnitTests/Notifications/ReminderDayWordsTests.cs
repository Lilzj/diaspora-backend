using System.Text.RegularExpressions;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Conversations.Catalog;
using Diaspora.Modules.Integrations.Catalog;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Domain.Policies;
using Diaspora.Modules.Notifications.Domain.Templates;
using Diaspora.Modules.Notifications.Extensibility.Routing;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// Reminders name their day for the day they arrive (19 Dec 2026).
/// <para>
/// A notice is written when its event happens and read when it is delivered. "Viewing today" was
/// written when the viewing was booked and arrived at 22:00 the evening before a viewing at 01:00;
/// "Interview tomorrow" reached a member who had booked it for later that day, because a reminder
/// whose moment has passed is sent at once. The day now comes from a <c>when</c> variable, counted
/// from the moment the message arrives, and only for a message nothing can hold.
/// </para>
/// <para>
/// These render the templates the catalogue seeds, not copies of them.
/// </para>
/// </summary>
public sealed class ReminderDayWordsTests
{
    private const string Mauritius = "Indian/Mauritius";

    /// <summary>Sat 14 Mar 2026 at 09:00 UTC: 13:00 in Mauritius.</summary>
    private static readonly DateTimeOffset Now = new(2026, 3, 14, 9, 0, 0, TimeSpan.Zero);

    /// <summary>A day word outside a <c>{variable}</c>: what a template cannot know when it is written.</summary>
    private static readonly Regex DayWord = new(
        @"\b(today|tomorrow|tonight|yesterday)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex Token = new(@"\{[^{}]*\}", RegexOptions.None, TimeSpan.FromSeconds(1));

    private readonly DefaultTemplateRenderer _renderer = new(new DefaultDeepLinkResolver(), new FakeClock(Now));

    // ── The viewing: Critical, three hours before ──────────────────────────────────────────────

    [Fact]
    public void A_viewing_just_after_midnight_is_tomorrow_in_the_reminder_the_evening_before()
    {
        // 01:00 on Sun 15 Mar in Mauritius, reminded three hours before: 22:00 on Sat 14 Mar.
        var viewing = new DateTimeOffset(2026, 3, 14, 21, 0, 0, TimeSpan.Zero);

        var rendered = Render(
            NotificationTemplateKeys.HousingViewingReminder, Viewing(viewing), Mauritius, viewing.AddHours(-3));

        rendered.Title.Should().Be("Viewing tomorrow at 01:00");
        rendered.Body.Should().Be(
            "Your viewing is tomorrow at 01:00, your local time. Open the listing for the address and directions.");
        rendered.ShortBody.Should().Be("Open the listing for the address and directions.");
    }

    [Fact]
    public void A_viewing_in_the_afternoon_is_today()
    {
        // 14:00 on Sat 14 Mar in Mauritius, reminded at 11:00.
        var viewing = new DateTimeOffset(2026, 3, 14, 10, 0, 0, TimeSpan.Zero);

        Render(NotificationTemplateKeys.HousingViewingReminder, Viewing(viewing), Mauritius, viewing.AddHours(-3))
            .Title.Should().Be("Viewing today at 14:00");
    }

    /// <summary>
    /// The zone is half the answer. Read in UTC, the reminder for a viewing at 01:00 in Mauritius
    /// says "today at 21:00": the hour and the day are both wrong, which is what every member read
    /// while nothing set their zone.
    /// </summary>
    [Fact]
    public void Whether_it_is_today_is_the_readers_own_zones_answer()
    {
        var viewing = new DateTimeOffset(2026, 3, 14, 21, 0, 0, TimeSpan.Zero);
        var reminded = viewing.AddHours(-3);

        Render(NotificationTemplateKeys.HousingViewingReminder, Viewing(viewing), "UTC", reminded)
            .Title.Should().Be("Viewing today at 21:00");
        Render(NotificationTemplateKeys.HousingViewingReminder, Viewing(viewing), Mauritius, reminded)
            .Title.Should().Be("Viewing tomorrow at 01:00");
    }

    // ── The interview: Critical, a day before ───────────────────────────────────────────────────

    [Fact]
    public void An_interview_booked_the_same_morning_is_today_in_the_reminder_sent_at_once()
    {
        // Booked at 13:00 in Mauritius for 17:00 the same day. A day before has passed, so the
        // reminder is sent now, and v1 told this member "Interview tomorrow".
        var interview = new DateTimeOffset(2026, 3, 14, 13, 0, 0, TimeSpan.Zero);

        var rendered = Render(NotificationTemplateKeys.JobInterviewReminder, Interview(interview), Mauritius, Now);

        rendered.Title.Should().Be("Interview today at 17:00");
        rendered.Body.Should().Be(
            "A reminder: your interview with Kite Labs for Senior React Native Developer is today at 17:00, your local time.");
        rendered.ShortBody.Should().Be("With Kite Labs, for Senior React Native Developer.");
    }

    [Fact]
    public void An_interview_reminded_a_day_before_is_tomorrow()
    {
        // 14:00 on Mon 16 Mar in Mauritius.
        var interview = new DateTimeOffset(2026, 3, 16, 10, 0, 0, TimeSpan.Zero);

        Render(NotificationTemplateKeys.JobInterviewReminder, Interview(interview), Mauritius, interview.AddHours(-24))
            .Title.Should().Be("Interview tomorrow at 14:00");
    }

    // ── The event: Normal, a day before ─────────────────────────────────────────────────────────

    /// <summary>
    /// Normal: quiet hours can hold the push past midnight and a digest can carry it to the morning,
    /// so the dispatcher passes no read moment and the start is written as a date, true whenever it
    /// arrives.
    /// </summary>
    [Fact]
    public void An_event_reminder_names_its_date()
    {
        // 19:00 on Sun 15 Mar in Mauritius.
        var starts = new DateTimeOffset(2026, 3, 15, 15, 0, 0, TimeSpan.Zero);

        var rendered = Render(NotificationTemplateKeys.EventReminder, Event(starts), Mauritius, readAt: null);

        rendered.Title.Should().Be("Lagos Supper Club");
        rendered.Body.Should().Be("This starts on Sun 15 Mar at 19:00. You said you were going.");
        rendered.ShortBody.Should().Be("Starts on Sun 15 Mar at 19:00. You said you were going.");
    }

    [Fact]
    public void A_reader_of_another_language_gets_their_cultures_date_and_time()
    {
        var viewing = new DateTimeOffset(2026, 3, 14, 10, 0, 0, TimeSpan.Zero);
        var seed = Seed(NotificationTemplateKeys.HousingViewingReminder);
        var french = seed with
        {
            Localizations =
            [
                .. seed.Localizations,
                new TemplateLocalizationSeed { Language = "fr", Title = "Visite {scheduledfor}", Body = "Votre visite." }
            ]
        };

        var rendered = _renderer.Render(new TemplateRenderRequest
        {
            Template = Build(french),
            Language = "fr",
            TimeZoneId = Mauritius,
            Values = Viewing(viewing),
            ReadAt = viewing.AddHours(-3)
        });

        rendered.IsSuccess.Should().BeTrue();
        rendered.Value.Title.Should().Be(
            "Visite " + TimeZoneInfo.ConvertTime(viewing, TimeZoneInfo.FindSystemTimeZoneById(Mauritius))
                .ToString("f", System.Globalization.CultureInfo.GetCultureInfo("fr")));
    }

    // ── Who knows the day ───────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(NotificationPriority.Critical, true)]
    [InlineData(NotificationPriority.High, false)]
    [InlineData(NotificationPriority.Normal, false)]
    [InlineData(NotificationPriority.Low, false)]
    [InlineData(NotificationPriority.Silent, false)]
    public void Only_a_message_nothing_can_hold_knows_the_day_it_arrives(NotificationPriority priority, bool known) =>
        NotificationPriorityPolicy.ArrivesWhenScheduled(priority).Should().Be(known);

    [Fact]
    public void Every_priority_is_decided_above() =>
        Enum.GetValues<NotificationPriority>().Should().HaveCount(5, "a new priority has to be decided in the theory above");

    [Theory]
    [InlineData("housing.viewing.reminder", "housing.viewing.reminder.v2", NotificationPriority.Critical)]
    [InlineData("jobs.interview.reminder", "jobs.interview.reminder.v2", NotificationPriority.Critical)]
    [InlineData("events.reminder", "events.reminder.v2", NotificationPriority.Normal)]
    public void Each_reminder_is_sent_as_its_new_template(string ruleKey, string templateKey, NotificationPriority priority)
    {
        var rule = Rules().Single(rule => rule.Key == ruleKey);

        // A new key, because the seeder never updates a template that already exists; the rule is
        // refreshed on start, so pointing it here is what reaches production.
        rule.TemplateKey.Should().Be(templateKey);
        rule.Priority.Should().Be(priority);
        Seeds().Should().ContainSingle(seed => seed.Key == templateKey);
    }

    // ── The sweep ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// No template the catalogues seed writes a day as a word. A template is written when its event
    /// happens; "today" in it is the day it was written, not the day it is read.
    /// </summary>
    [Fact]
    public void No_template_writes_a_day_it_cannot_know()
    {
        var texts = TemplateTexts().ToList();

        texts.Select(text => text.Key).Distinct().Should().HaveCountGreaterThan(100, "the sweep has to read the templates it checks");

        var offenders = texts
            .Where(text => DayWord.IsMatch(Token.Replace(text.Text, string.Empty)))
            .Select(text => $"{text.Key}: \"{text.Text}\"")
            .ToList();

        offenders.Should().BeEmpty(
            "a day word is true only on the day it was written; use a `when` variable ({0} found):{1}{2}",
            offenders.Count,
            Environment.NewLine,
            string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("Viewing today", true)]
    [InlineData("Interview tomorrow with {employername}.", true)]
    [InlineData("{title} is tomorrow", true)]
    [InlineData("Viewing {scheduledfor}", false)]
    [InlineData("Your {today} total", false)]
    public void The_sweep_finds_the_words_v1_used(string text, bool found) =>
        DayWord.IsMatch(Token.Replace(text, string.Empty)).Should().Be(found);

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private RenderedTemplate Render(
        string key, IReadOnlyDictionary<string, object?> values, string zone, DateTimeOffset? readAt)
    {
        var result = _renderer.Render(new TemplateRenderRequest
        {
            Template = Build(Seed(key)),
            Language = "en",
            TimeZoneId = zone,
            Values = values,
            ReadAt = readAt
        });

        result.IsSuccess.Should().BeTrue();

        return result.Value;
    }

    private static Dictionary<string, object?> Viewing(DateTimeOffset at) =>
        new(StringComparer.OrdinalIgnoreCase) { ["scheduledfor"] = at, ["listingid"] = "8f2c" };

    private static Dictionary<string, object?> Interview(DateTimeOffset at) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["jobtitle"] = "Senior React Native Developer",
            ["employername"] = "Kite Labs",
            ["scheduledat"] = at,
            ["jobid"] = "8f2c"
        };

    private static Dictionary<string, object?> Event(DateTimeOffset at) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = "Lagos Supper Club", ["eventid"] = "8f2c", ["startsat"] = at
        };

    private static NotificationTemplate Build(NotificationTemplateSeed seed) =>
        new NotificationTemplateSeedAssembler(NullLogger<NotificationTemplateSeedAssembler>.Instance)
            .Build(seed, new FakeGuidGenerator(), Now)!;

    private static NotificationTemplateSeed Seed(string key) => Seeds().Single(seed => seed.Key == key);

    private static IEnumerable<NotificationTemplateSeed> Seeds() =>
        Contributors<INotificationTemplateContributor>().SelectMany(contributor => contributor.GetTemplates());

    private static IEnumerable<NotificationRuleSeed> Rules() =>
        Contributors<INotificationRuleContributor>().SelectMany(contributor => contributor.GetRules());

    /// <summary>Every public, constructible contributor in the four modules that contribute notices.</summary>
    private static List<T> Contributors<T>()
    {
        var found = new[]
            {
                typeof(CommerceNotificationTemplateContributor),
                typeof(AutomationNotificationTemplateContributor),
                typeof(ConversationNotificationTemplateContributor),
                typeof(IntegrationNotificationTemplateContributor)
            }
            .Select(anchor => anchor.Assembly)
            .Distinct()
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                && typeof(T).IsAssignableFrom(type)
                && type.GetConstructor(Type.EmptyTypes) is not null)
            .Select(type => (T)Activator.CreateInstance(type)!)
            .ToList();

        found.Should().NotBeEmpty();

        return found;
    }

    /// <summary>Every string of every seeded template a member can read, with its key.</summary>
    private static IEnumerable<(string Key, string Text)> TemplateTexts()
    {
        foreach (var seed in Seeds())
        {
            foreach (var localization in seed.Localizations)
            {
                foreach (var text in new[]
                         {
                             localization.Title, localization.Body, localization.ShortBody, localization.PluralBody
                         })
                {
                    if (!string.IsNullOrEmpty(text))
                    {
                        yield return (seed.Key, text);
                    }
                }
            }

            foreach (var variant in seed.Variants)
            {
                foreach (var text in new[] { variant.Title, variant.Body })
                {
                    if (!string.IsNullOrEmpty(text))
                    {
                        yield return (seed.Key, text);
                    }
                }
            }

            foreach (var action in seed.Actions)
            {
                if (!string.IsNullOrEmpty(action.Label))
                {
                    yield return (seed.Key, action.Label);
                }
            }
        }
    }
}
