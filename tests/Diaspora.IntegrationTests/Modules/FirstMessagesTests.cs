using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What somebody is told from signing up until a reviewer has their documents — 24 Dec 2026.
/// <para>
/// The first of it was "Your Diaspora account is now PhoneVerificationPending", in the app, by push and by email,
/// while they were typing in the code from the text message. The welcome had arrived a moment earlier.
/// </para>
/// </summary>
[Collection(EmailCollection.Name)]
public sealed class FirstMessagesTests : TrustOutcomeTestBase
{
    private const string Welcome = "Welcome to Diaspora, Amara Okafor";
    private const string AccountChanged = "Your account status changed";

    private readonly EmailRecordingWebApplicationFactory _host;

    public FirstMessagesTests(EmailRecordingWebApplicationFactory factory) : base(factory) => _host = factory;

    [Fact]
    public async Task A_new_member_is_welcomed_and_not_told_what_they_have_just_done()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        var member = SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
        var check = await AskAboutThemselvesAsync(member);

        var (inbox, mailbox) = await ToldAsync(phone, member);

        inbox.Should().ContainKey(Welcome).And.NotContainKey(AccountChanged);
        mailbox.Should().Equal(Welcome);

        // Somebody else's doing, and the first they hear of what became of their documents.
        await TakeAsync(check);
        (inbox, mailbox) = await ToldAsync(phone, member);

        inbox.Should().Contain(AccountChanged, "Your Diaspora account is now being reviewed for verification.");
        mailbox.Should().Equal(Welcome, AccountChanged);
    }

    /// <summary>The body of each message in the app by its title, and the subject of each email, oldest first.</summary>
    private async Task<(IReadOnlyDictionary<string, string> Inbox, IReadOnlyList<string> Mailbox)> ToldAsync(
        string phone, Person member)
    {
        await _host.DeliverAsync();

        var answer = await member.Client.GetAsync("/api/v1/notifications?take=50");
        await SucceededAsync(answer);

        using var body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        return (
            body.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
                .GroupBy(item => item.GetProperty("title").GetString()!)
                .ToDictionary(items => items.Key, items => items.First().GetProperty("body").GetString()!),
            [.. _host.Emails.To(EmailFor(phone)).Select(email => email.Subject)]);
    }
}
