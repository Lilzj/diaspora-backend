using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What an approval says to the member, in the app and in their mailbox — 23 Dec 2026.
/// <para>
/// Each comes by the route a member really takes, because one set of words went out for all of them. Somebody who had
/// typed in the code from a text message read that new capabilities were unlocked on their account, and so did a
/// landlord whose company had passed.
/// </para>
/// <para>
/// An answer that somebody waited for is emailed too, in the same words. What they have just confirmed themselves is
/// not (owner, 24 Dec 2026).
/// </para>
/// </summary>
[Collection(EmailCollection.Name)]
public sealed class ApprovedCheckNoticeTests : TrustOutcomeTestBase
{
    private const string Thanks =
        "Thank you for confirming it. Your Trust Centre shows your other checks, and what each of them is for.";

    /// <summary>Everybody who signs up reads this one first.</summary>
    private static readonly Message PhoneConfirmed = new("Your phone number is confirmed", Thanks);

    private readonly EmailRecordingWebApplicationFactory _host;

    public ApprovedCheckNoticeTests(EmailRecordingWebApplicationFactory factory) : base(factory) => _host = factory;

    [Fact]
    public async Task Confirming_a_number_and_an_address_says_just_that_and_is_not_emailed()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        await ConfirmEmailAsync(auth.User.Id, EmailFor(phone));

        var (inbox, mailbox) = await ToldAsync(phone, auth.Tokens.AccessToken);

        inbox.Should().BeEquivalentTo([PhoneConfirmed, new Message("Your email address is confirmed", Thanks)]);
        mailbox.Should().BeEmpty();
    }

    [Fact]
    public async Task A_check_on_a_landlords_company_says_nothing_about_the_landlord()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        var landlord = SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
        await SucceededAsync(await landlord.Client.PostAsJsonAsync(
            "/api/v1/housing/landlords",
            new { displayName = "Harbour Lettings", kind = "EstateAgent", countryCode = "MU" }));

        await DecideAsync(
            await IdentityApiClient.ReadDataAsync<Guid>(await landlord.Client.PostAsJsonAsync(
                "/api/v1/housing/landlords/me/verification", await EvidenceAsync(landlord))),
            Approve);

        var (inbox, mailbox) = await ToldAsync(phone, auth.Tokens.AccessToken);
        var approved = new Message("Verification approved", "Your business verification was approved.");

        inbox.Should().BeEquivalentTo([PhoneConfirmed, approved]);
        mailbox.Should().Equal(approved);
    }

    [Fact]
    public async Task A_check_on_the_person_says_that_they_are_verified()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();

        await DecideAsync(
            await AskAboutThemselvesAsync(SignedInAs(auth.User.Id, auth.Tokens.AccessToken)), Approve);

        var (inbox, mailbox) = await ToldAsync(phone, auth.Tokens.AccessToken);
        var verified = new Message(
            "You are verified on Diaspora",
            "Your identity verification was approved, and you are a verified member. Verified members can post, sell, "
                + "list homes and advertise jobs.");

        inbox.Should().BeEquivalentTo([PhoneConfirmed, verified]);
        mailbox.Should().Equal(verified);
    }

    private sealed record Message(string Title, string Body);

    /// <summary>
    /// Everything a member has been told about their checks, in the app and by email. Email is switched off for
    /// everybody who signs up, so what arrives there is what goes out all the same.
    /// </summary>
    private async Task<(IReadOnlyList<Message> Inbox, IReadOnlyList<Message> Mailbox)> ToldAsync(
        string phone, string token)
    {
        await _host.DeliverAsync();

        var answer = await SignedInAs(Guid.Empty, token).Client.GetAsync("/api/v1/notifications?take=50");
        await SucceededAsync(answer);

        using var body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        List<Message> inbox =
        [
            .. body.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
                .Where(item => item.TryGetProperty("entityType", out var about) && about.GetString() == "verification")
                .Select(item => new Message(
                    item.GetProperty("title").GetString()!, item.GetProperty("body").GetString()!))
        ];

        var emails = _host.Emails.To(EmailFor(phone));
        emails.Should().Contain(email => email.CategoryKey != "trust", "a mailbox that gets nothing proves nothing");

        return (inbox,
        [
            .. emails.Where(email => email.CategoryKey == "trust")
                .Select(email => new Message(email.Subject, email.Body))
        ]);
    }
}
