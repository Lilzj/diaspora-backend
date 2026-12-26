using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The "Email" switch in the app's settings, from the request the app sends to the email that follows.
/// <para>
/// Until 24 Dec 2026 it sent nothing. Each kind of notice has an email setting of its own, which starts as
/// false, and that was read as a "no" nobody had said. Now the switch brings an email for every kind the member
/// has on, except one they stopped (owner, 24 Dec 2026).
/// </para>
/// </summary>
[Collection(EmailCollection.Name)]
public sealed class EmailSwitchTests : EmailTestBase
{
    private const string Jobs = "jobs";
    private const string OfferReminder = "jobs.offer.reminder";

    public EmailSwitchTests(EmailRecordingWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Switching_email_on_is_all_it_takes()
    {
        var person = await PersonAsync();
        await ToldOfAnInterviewAsync(person);
        EmailsTo(person, Jobs).Should().BeEmpty("email starts switched off");

        await SetAsync(person, new { email = true });
        await ToldOfAnInterviewAsync(person);

        EmailsTo(person, Jobs).Should().ContainSingle();
        (await SubscriptionAsync(person, Jobs)).EmailEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task A_kind_they_unsubscribed_from_stays_quiet_until_they_ask_for_it_again()
    {
        var person = await PersonAsync();
        await UnsubscribeAsync(person, Jobs);

        await SetAsync(person, new { email = true });
        await SetAsync(person, new { email = false });
        await SetAsync(person, new { email = true });
        await ToldOfAnInterviewAsync(person);

        EmailsTo(person, Jobs).Should().BeEmpty();
        var stopped = await SubscriptionAsync(person, Jobs);
        stopped.EmailEnabled.Should().BeFalse();
        stopped.UnsubscribedAt.Should().NotBeNull();
        stopped.UnsubscribeSource.Should().Be(CategoryPreference.Sources.EmailLink);

        // What the button in the app sends.
        await SetAsync(person, new { categoryChannels = new[] { new { categoryKey = Jobs, email = true } } });
        await ToldOfAnInterviewAsync(person);

        EmailsTo(person, Jobs).Should().ContainSingle();
        var again = await SubscriptionAsync(person, Jobs);
        again.EmailEnabled.Should().BeTrue();
        again.UnsubscribedAt.Should().BeNull();
    }

    [Fact]
    public async Task A_kind_that_is_off_sends_no_email_and_one_that_is_on_again_does()
    {
        var person = await PersonAsync();

        // Off and on again before email is on: that used to leave the kind without emails for good.
        await SetAsync(person, new { categories = new { jobs = false } });
        await SetAsync(person, new { email = true });
        await ToldOfAnInterviewAsync(person);
        EmailsTo(person, Jobs).Should().BeEmpty();
        (await SubscriptionAsync(person, Jobs)).EmailEnabled.Should().BeFalse();

        await SetAsync(person, new { email = false });
        await SetAsync(person, new { categories = new { jobs = true } });
        await SetAsync(person, new { email = true });
        await ToldOfAnInterviewAsync(person);

        EmailsTo(person, Jobs).Should().ContainSingle();
    }

    [Fact]
    public async Task No_emails_of_one_kind_is_kept_with_its_date()
    {
        var person = await PersonAsync();
        await SetAsync(person, new { email = true });

        await SetAsync(person, new { categoryChannels = new[] { new { categoryKey = Jobs, email = false } } });
        await ToldOfAnInterviewAsync(person);

        EmailsTo(person, Jobs).Should().BeEmpty();
        var stopped = await SubscriptionAsync(person, Jobs);
        stopped.UnsubscribedAt.Should().NotBeNull();
        stopped.UnsubscribeSource.Should().Be(CategoryPreference.Sources.App);
    }

    [Fact]
    public async Task Emails_about_the_safety_of_the_account_cannot_be_switched_off()
    {
        var person = await PersonAsync();

        using var response = await person.Client.PutAsJsonAsync(
            "/api/v1/notifications/preferences",
            new { categoryChannels = new[] { new { categoryKey = "security", email = false } } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await SubscriptionAsync(person, "security")).EmailEnabled.Should().BeTrue();
    }

    /// <summary>A reminder is planned with the offer and sent two days before it runs out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reminder_planned_earlier_follows_the_switch_as_it_is_on_its_day(bool stillOn)
    {
        var person = await PersonAsync();
        var today = DateTimeOffset.UtcNow;
        await SetAsync(person, new { email = true });
        await OfferAsync(person, today, today.AddDays(6));
        await Factory.DeliverAsync();
        EmailsTo(person, Jobs).Should().ContainSingle("the offer itself goes out at once");

        await SetAsync(person, new { email = stillOn });
        Factory.Clock.MoveTo(today.AddDays(4).AddHours(1));
        await Factory.DeliverAsync();

        EmailsTo(person, Jobs).Should().HaveCount(stillOn ? 2 : 1);
        var reminder = (await NoticesAsync(person, Jobs)).Single(notice => notice.Rule == OfferReminder);
        reminder.InApp.Should().Be(DeliveryStatus.Delivered);
        reminder.WhyNoEmail.Should().Be(stillOn ? null : SuppressionReasons.ChannelDisabled);
    }

    /// <summary>It is for somebody who signs up and does not come back, so it does not wait for the switch.</summary>
    [Fact]
    public async Task The_welcome_is_emailed_to_somebody_new()
    {
        var person = await PersonAsync();

        person.SentAtSignUp.Should().ContainSingle(email => email.CategoryKey == "platform");
    }

    private async Task ToldOfAnInterviewAsync(Person person)
    {
        await InterviewAsync(person, DateTimeOffset.UtcNow.AddDays(3));
        await Factory.DeliverAsync();
    }

    private async Task UnsubscribeAsync(Person person, string kind)
    {
        using var stranger = Factory.CreateClient();
        using var response = await stranger.PostAsync(
            new Uri($"/unsubscribe/{TokenFor(person, kind)}", UriKind.Relative),
            new FormUrlEncodedContent([KeyValuePair.Create("List-Unsubscribe", "One-Click")]));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private Task OfferAsync(Person person, DateTimeOffset made, DateTimeOffset expires) =>
        Factory.PublishFactsAsync(new OfferExtendedIntegrationEvent
        {
            OfferId = Guid.NewGuid(),
            ApplicationId = Guid.NewGuid(),
            JobId = Guid.NewGuid(),
            EmployerId = Guid.NewGuid(),
            CandidateId = Guid.NewGuid(),
            CandidateUserId = person.Id,
            JobTitle = "Care assistant",
            EmployerName = "Leeds Care",
            SalaryAmount = 24000,
            CurrencyCode = "GBP",
            SalaryPeriod = "Yearly",
            ExpiresAt = expires,
            ExtendedAt = made
        });
}
