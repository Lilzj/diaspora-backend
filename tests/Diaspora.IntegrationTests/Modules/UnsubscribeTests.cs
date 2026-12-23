using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Email;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Application.Preferences;
using Diaspora.Modules.Notifications.Contracts.V1.Responses;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Platform.Operations.Resilience;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Unsubscribing, from the link in an email to what is still sent afterwards (23 Dec 2026).
/// <para>
/// Every email that may be switched off carried this link, and nothing answered at its address. What writes it
/// and what redeems it were each tested, and the address between them was not. So these start where a member
/// does: the link is the real sender's, made from the address production is set to, and followed on the real host.
/// </para>
/// </summary>
[Collection(EmailCollection.Name)]
public sealed partial class UnsubscribeTests : IdentityTestCore<EmailRecordingWebApplicationFactory>
{
    private const string Verification = "trust";
    private const string Jobs = "jobs";

    public UnsubscribeTests(EmailRecordingWebApplicationFactory factory) : base(factory) { }

    // ── The link ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Opening_the_link_changes_nothing_and_its_button_unsubscribes()
    {
        var person = await PersonAsync();
        await CheckRanOutAsync(person);
        var link = await LinkInAsync(EmailsTo(person, Verification).Should().ContainSingle().Subject);

        // A mail scanner opens every link in an email, and more than once.
        await SaysAsync(HttpMethod.Get, link, HttpStatusCode.OK, "Stop these emails?");
        var page = await SaysAsync(HttpMethod.Get, link, HttpStatusCode.OK, "Stop these emails?");
        (await SubscriptionAsync(person, Verification)).UnsubscribedAt.Should().BeNull("nobody has pressed anything");

        var button = FormAddress().Match(page).Groups["address"].Value;
        await SaysAsync(HttpMethod.Post, button, HttpStatusCode.OK, "You are unsubscribed");

        var after = await SubscriptionAsync(person, Verification);
        after.UnsubscribedAt.Should().NotBeNull();
        after.EmailEnabled.Should().BeFalse();
    }

    /// <summary>What Gmail and Outlook send when somebody presses their own "Unsubscribe" (RFC 8058).</summary>
    [Fact]
    public async Task A_mail_app_unsubscribes_somebody_with_one_request()
    {
        var person = await PersonAsync();
        await CheckRanOutAsync(person);

        await UnsubscribeFromAsync(EmailsTo(person, Verification).Should().ContainSingle().Subject);

        (await SubscriptionAsync(person, Verification)).UnsubscribedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task A_link_that_cannot_work_gets_a_page_that_says_why()
    {
        var person = await PersonAsync();
        await CheckRanOutAsync(person);
        var link = await LinkInAsync(EmailsTo(person, Verification).Should().ContainSingle().Subject);

        async Task RefusedAsync(string address, HttpStatusCode status, string title)
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                (await SaysAsync(method, address, status, title)).Should().NotContain("<form");
            }
        }

        await RefusedAsync(link[..^3], HttpStatusCode.NotFound, "This link does not work");

        // No email about the safety of an account has the link. This is one that somebody made up from their own.
        await RefusedAsync(
            $"/unsubscribe/{TokenFor(person, "security")}", HttpStatusCode.Conflict, "These emails cannot be switched off");

        (await SubscriptionAsync(person, Verification)).UnsubscribedAt.Should().BeNull();

        Factory.Clock.MoveTo(DateTimeOffset.UtcNow.AddDays(91));
        await RefusedAsync(link, HttpStatusCode.NotFound, "This link does not work");
    }

    // ── What is sent afterwards ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// The first two are sent to somebody whose email is switched off: a check that ran out, because it is about
    /// their account, and one that was taken back, because it is urgent. Both carry the link (owner, 23 Dec 2026).
    /// </summary>
    [Fact]
    public async Task No_email_of_that_kind_follows_and_each_notice_is_still_in_the_app()
    {
        var person = await PersonAsync();
        await CheckRanOutAsync(person);
        await CheckTakenBackAsync(person);

        var sent = EmailsTo(person, Verification);
        sent.Should().HaveCount(2, "they start with email switched off, and get these all the same");
        await UnsubscribeFromAsync(sent[^1]);

        await CheckRanOutAsync(person);
        await CheckTakenBackAsync(person);

        EmailsTo(person, Verification).Should().HaveCount(2);

        (await NoticesAsync(person, Verification)).TakeLast(2).Should().Equal(
            new Notice("trust.verification.expired",
                DeliveryStatus.Delivered, DeliveryStatus.Suppressed, SuppressionReasons.Unsubscribed),
            new Notice("trust.verification.revoked",
                DeliveryStatus.Delivered, DeliveryStatus.Suppressed, SuppressionReasons.Unsubscribed));
    }

    /// <summary>A reminder is planned when the interview is made, and sent the day before it.</summary>
    [Fact]
    public async Task An_email_that_was_waiting_for_its_day_is_not_sent_either()
    {
        var person = await PersonAsync();
        var today = DateTimeOffset.UtcNow;

        await InterviewAsync(person, today.AddDays(3));
        await InterviewAsync(person, today.AddDays(6));
        await Factory.DeliverAsync();
        EmailsTo(person, Jobs).Should().BeEmpty();

        Factory.Clock.MoveTo(today.AddDays(2).AddHours(1));
        await Factory.DeliverAsync();
        await UnsubscribeFromAsync(EmailsTo(person, Jobs).Should().ContainSingle().Subject);

        Factory.Clock.MoveTo(today.AddDays(5).AddHours(1));
        await Factory.DeliverAsync();

        EmailsTo(person, Jobs).Should().ContainSingle("the second was planned before they unsubscribed");

        var reminders = (await NoticesAsync(person, Jobs))
            .Where(notice => notice.Rule == "jobs.interview.reminder")
            .ToList();
        reminders.Should().HaveCount(2).And.OnlyContain(notice => notice.InApp == DeliveryStatus.Delivered);
        reminders[^1].WhyNoEmail.Should().Be(SuppressionReasons.Unsubscribed);
    }

    /// <summary>
    /// The settings screen sends one switch for a kind of notice, and says nothing about the link. Until
    /// 23 Dec 2026 each of these changes forgot that somebody had used it.
    /// </summary>
    [Fact]
    public async Task It_stands_until_they_ask_for_those_emails_in_the_app()
    {
        var person = await PersonAsync();
        await CheckRanOutAsync(person);
        await UnsubscribeFromAsync(EmailsTo(person, Verification).Should().ContainSingle().Subject);

        await SetAsync(person, new { categories = new { trust = false } });
        await SetAsync(person, new { categories = new { trust = true } });
        await SetAsync(person, new { categoryChannels = new[] { new { categoryKey = Verification, push = false } } });
        await SetAsync(person, new { email = true });
        await CheckRanOutAsync(person);

        EmailsTo(person, Verification).Should().ContainSingle("none of that was about emails of this kind");

        // With email on, this is how the screen asks for them.
        await SetAsync(person, new { categories = new { trust = false } });
        await SetAsync(person, new { categories = new { trust = true } });
        await CheckRanOutAsync(person);

        EmailsTo(person, Verification).Should().HaveCount(2);
        (await SubscriptionAsync(person, Verification)).UnsubscribedAt.Should().BeNull();
    }

    // ── Setting up ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(
        Guid Id, string Email, HttpClient Client, IReadOnlyCollection<EmailMessage> SentAtSignUp);

    private async Task<Person> PersonAsync()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        // What signing up sends goes out first, and is not counted. One of those emails is about a check as well.
        await Factory.DeliverAsync();

        return new Person(auth.User.Id, EmailFor(phone), client, [.. Factory.Emails.To(EmailFor(phone))]);
    }

    private async Task CheckRanOutAsync(Person person)
    {
        await Factory.PublishFactsAsync(new VerificationExpiredIntegrationEvent
        {
            VerificationId = Guid.NewGuid(),
            UserId = person.Id,
            VerificationType = "Address",
            ExpiredAt = DateTimeOffset.UtcNow
        });

        await Factory.DeliverAsync();
    }

    private async Task CheckTakenBackAsync(Person person)
    {
        await Factory.PublishFactsAsync(new VerificationRevokedIntegrationEvent
        {
            VerificationId = Guid.NewGuid(),
            UserId = person.Id,
            VerificationType = "Address",
            Reason = "The document belongs to somebody else.",
            RevokedAt = DateTimeOffset.UtcNow
        });

        await Factory.DeliverAsync();
    }

    private Task InterviewAsync(Person person, DateTimeOffset at) =>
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

    private static async Task SetAsync(Person person, object settings)
    {
        using var response = await person.Client.PutAsJsonAsync("/api/v1/notifications/preferences", settings);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // ── Following the link ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Where the link in this email leads on this host. Written by the sender a deployment runs, from the address
    /// in <c>fly.toml</c>, both into the email's words and into the header a mail app reads.
    /// </summary>
    private async Task<string> LinkInAsync(EmailMessage email)
    {
        var deployment = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot.Current.FullName, "fly.toml"));
        var provider = Substitute.For<IEmailGateway>();
        OutboundEmail? written = null;

        provider.IsConfigured.Returns(true);
        provider.Provider.Returns("test");
        provider.SendAsync(Arg.Do<OutboundEmail>(sent => written = sent), Arg.Any<CancellationToken>())
            .Returns(new EmailDispatch("test", "1"));

        var sender = new GatewayEmailSender(
            provider,
            new StaticOptionsMonitor<EmailOptions>(new EmailOptions
            {
                From = new EmailSenderIdentity { Address = "hello@diaspora.test" },
                UnsubscribeBaseUrl = DeployedAddress().Match(deployment).Groups["address"].Value
            }),
            Factory.Services.GetRequiredService<IResilienceExecutor>(),
            NullLogger<GatewayEmailSender>.Instance);

        (await sender.SendAsync(email)).Succeeded.Should().BeTrue();

        var link = written!.UnsubscribeUrl.Should().NotBeNull().And.Subject!;
        written.TextBody.Should().Contain(link);
        written.HtmlBody.Should().Contain(link);

        return new Uri(link).PathAndQuery;
    }

    private async Task UnsubscribeFromAsync(EmailMessage email) =>
        await SaysAsync(HttpMethod.Post, await LinkInAsync(email), HttpStatusCode.OK, "You are unsubscribed");

    /// <summary>
    /// The page at this address, for somebody who is not signed in. A POST is the one a mail provider sends, and
    /// the button's own differs from it only in a body that nothing reads.
    /// </summary>
    private async Task<string> SaysAsync(HttpMethod method, string address, HttpStatusCode status, string title)
    {
        using var stranger = Factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(address, UriKind.Relative));

        if (method == HttpMethod.Post)
        {
            request.Content = new FormUrlEncodedContent([KeyValuePair.Create("List-Unsubscribe", "One-Click")]);
        }

        using var response = await stranger.SendAsync(request);
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        response.StatusCode.Should().Be(status, page);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        page.Should().Contain($"<title>{title}</title>");

        return page;
    }

    private string TokenFor(Person person, string kind)
    {
        using var scope = Factory.Services.CreateScope();

        return scope.ServiceProvider.GetRequiredService<UnsubscribeTokenFactory>()
            .Create(UserId.From(person.Id), kind);
    }

    // ── Reading back ────────────────────────────────────────────────────────────────────────────

    private List<EmailMessage> EmailsTo(Person person, string kind) =>
        [.. Factory.Emails.To(person.Email).Except(person.SentAtSignUp).Where(email => email.CategoryKey == kind)];

    /// <summary>What the member's own settings say about emails of this kind.</summary>
    private static async Task<NotificationSubscriptionResponse> SubscriptionAsync(Person person, string kind)
    {
        var answer = await person.Client.GetFromJsonAsync<JsonElement>(
            "/api/v1/notifications/preferences/subscriptions");

        return answer.GetProperty("data")
            .Deserialize<List<NotificationSubscriptionResponse>>(JsonSerializerOptions.Web)!
            .Single(row => row.CategoryKey == kind);
    }

    private sealed record Notice(string? Rule, DeliveryStatus? InApp, DeliveryStatus? Email, string? WhyNoEmail);

    /// <summary>What became of each notice of this kind, in the app and by email, oldest first.</summary>
    private Task<List<Notice>> NoticesAsync(Person person, string kind) =>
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

    [GeneratedRegex("<form method=\"post\" action=\"(?<address>[^\"]+)\">")]
    private static partial Regex FormAddress();

    [GeneratedRegex(@"Email__UnsubscribeBaseUrl\s*=\s*'(?<address>[^']+)'")]
    private static partial Regex DeployedAddress();
}
