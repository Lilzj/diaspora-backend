using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Preferences;
using Diaspora.Modules.Notifications.Contracts.V1.Responses;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// A member, their settings, what they are told and which of it is emailed. For the classes of
/// <see cref="EmailCollection"/>, whose clock it puts back after each test.
/// </summary>
public abstract class EmailTestBase : IdentityTestCore<EmailRecordingWebApplicationFactory>
{
    protected EmailTestBase(EmailRecordingWebApplicationFactory factory) : base(factory) { }

    protected sealed record Person(
        Guid Id, string Email, HttpClient Client, IReadOnlyCollection<EmailMessage> SentAtSignUp);

    protected async Task<Person> PersonAsync()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        // What signing up sends goes out first, and is not counted.
        await Factory.DeliverAsync();

        return new Person(auth.User.Id, EmailFor(phone), client, [.. Factory.Emails.To(EmailFor(phone))]);
    }

    protected Task InterviewAsync(Person person, DateTimeOffset at) =>
        Factory.PublishFactsAsync(new InterviewScheduledIntegrationEvent
        {
            InterviewId = Guid.NewGuid(),
            ApplicationId = Guid.NewGuid(),
            JobId = Guid.NewGuid(),
            EmployerId = Guid.NewGuid(),
            CandidateId = Guid.NewGuid(),
            CandidateUserId = person.Id,
            JobTitle = "Care assistant",
            EmployerName = "Leeds Care",
            Mode = "Video",
            ScheduledAt = at,
            DurationMinutes = 30,
            RoundNumber = 1,
            IsReschedule = false
        });

    protected static async Task SetAsync(Person person, object settings)
    {
        using var response = await person.Client.PutAsJsonAsync("/api/v1/notifications/preferences", settings);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    protected string TokenFor(Person person, string kind)
    {
        using var scope = Factory.Services.CreateScope();

        return scope.ServiceProvider.GetRequiredService<UnsubscribeTokenFactory>()
            .Create(UserId.From(person.Id), kind);
    }

    protected List<EmailMessage> EmailsTo(Person person, string kind) =>
        [.. Factory.Emails.To(person.Email).Except(person.SentAtSignUp).Where(email => email.CategoryKey == kind)];

    /// <summary>What the member's own settings say about emails of this kind.</summary>
    protected static async Task<NotificationSubscriptionResponse> SubscriptionAsync(Person person, string kind)
    {
        var answer = await person.Client.GetFromJsonAsync<JsonElement>(
            "/api/v1/notifications/preferences/subscriptions");

        return answer.GetProperty("data")
            .Deserialize<List<NotificationSubscriptionResponse>>(JsonSerializerOptions.Web)!
            .Single(row => row.CategoryKey == kind);
    }

    protected sealed record Notice(string? Rule, DeliveryStatus? InApp, DeliveryStatus? Email, string? WhyNoEmail);

    /// <summary>What became of each notice of this kind, in the app and by email, oldest first.</summary>
    protected Task<List<Notice>> NoticesAsync(Person person, string kind) =>
        Factory.ReadAsync(async db => (await db.Set<Notification>().AsNoTracking()
                .Where(row => row.RecipientUserId == UserId.From(person.Id) && row.CategoryKey == kind)
                .OrderBy(row => row.CreatedAt)
                .ToListAsync())
            .Select(row => new Notice(
                row.RuleKey,
                row.DeliveryFor(NotificationChannelKind.InApp)?.Status,
                row.DeliveryFor(NotificationChannelKind.Email)?.Status,
                row.DeliveryFor(NotificationChannelKind.Email)?.ReasonCode))
            .ToList());

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }
}
