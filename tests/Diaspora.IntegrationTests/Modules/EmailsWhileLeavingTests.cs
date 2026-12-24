using System.Net.Http.Json;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The emails somebody still gets who has asked for their account to be deleted (23 Dec 2026). The ones about the
/// deletion itself go another way, and <c>AccountDeletionTests</c> has them.
/// </summary>
[Collection(EmailCollection.Name)]
public sealed class EmailsWhileLeavingTests : IdentityTestCore<EmailRecordingWebApplicationFactory>
{
    public EmailsWhileLeavingTests(EmailRecordingWebApplicationFactory factory) : base(factory) { }

    /// <summary>A check that ran out is emailed even to a member who has email switched off.</summary>
    [Fact]
    public async Task Only_those_that_nobody_can_switch_off_until_they_sign_in_again()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        var member = auth.User.Id;
        await Factory.DeliverAsync();
        var before = Factory.Emails.To(EmailFor(phone)).Count;

        List<string> Sent() =>
            [.. Factory.Emails.To(EmailFor(phone)).Skip(before).Select(email => email.CategoryKey)];

        await CheckRanOutAsync(member);
        Sent().Should().Equal("trust");

        Api.Authenticate(auth.Tokens.AccessToken);
        var asked = await HttpClient.PostAsJsonAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" });
        asked.IsSuccessStatusCode.Should().BeTrue(await asked.Content.ReadAsStringAsync());

        await CheckRanOutAsync(member);
        await SignInPausedAsync(member);
        Sent().Should().Equal(["trust", "security"], "somebody may be guessing the password");

        Api.ClearAuthentication();
        await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(await Api.LoginAsync(
            new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));

        await CheckRanOutAsync(member);
        Sent().Should().Equal("trust", "security", "trust");
    }

    private async Task CheckRanOutAsync(Guid member)
    {
        await Factory.PublishFactsAsync(new VerificationExpiredIntegrationEvent
        {
            VerificationId = Guid.NewGuid(),
            UserId = member,
            VerificationType = "Address",
            ExpiredAt = DateTimeOffset.UtcNow
        });

        await Factory.DeliverAsync();
    }

    private async Task SignInPausedAsync(Guid member)
    {
        await Factory.PublishFactsAsync(new UserSignInPausedIntegrationEvent
        {
            UserId = member,
            FailedAttempts = 5,
            PausedAt = DateTimeOffset.UtcNow,
            PausedUntil = DateTimeOffset.UtcNow.AddMinutes(15)
        });

        await Factory.DeliverAsync();
    }
}
