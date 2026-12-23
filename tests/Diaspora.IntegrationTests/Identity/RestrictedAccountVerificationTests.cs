using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using Diaspora.Platform.Messaging.Outbox.Model;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// What a check does for somebody whose account staff have suspended or closed.
/// <para>
/// Who a member is, and whether staff have stopped them, are two questions. A check answers the first and leaves
/// the second alone: a suspension stays until somebody lifts it, and the member then stands where their checks
/// have brought them. A closed account starts again from limited access, whatever was approved before.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class RestrictedAccountVerificationTests : TrustOutcomeTestBase
{
    private const string Accounts = "/api/v1/admin/accounts";
    private const string Actions = "/api/v1/admin/account-actions";
    private const string StaffNote = "Asked three buyers to pay outside the platform.";

    /// <summary>What staff read about an account they have suspended.</summary>
    private static readonly Account Suspended = new("Suspended", StaffNote, "FraudOrScam");

    public RestrictedAccountVerificationTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Suspended ───────────────────────────────────

    /// <summary>
    /// They may ask while they are suspended, and what they prove waits for them. Nothing is said to them about
    /// their account until it changes, which is when the suspension is lifted.
    /// <para>
    /// The photo is one they uploaded before. A suspended member may ask for a check, and may not upload anything.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("nothing", "VerificationPending")]
    [InlineData("an approval", "Verified")]
    [InlineData("a refusal", "LimitedAccess")]
    [InlineData("an approval and a withdrawal", "LimitedAccess")]
    public async Task A_suspension_stays_until_it_is_lifted_whatever_a_check_brings(string brings, string afterwards)
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        var member = auth.User.Id;
        var photo = await SignedInAs(member, auth.Tokens.AccessToken).Client.UploadDocumentAsync();

        var first = await StaffAsync();
        var second = await StaffAsync();
        await SuspendAsync(member, first, second);
        var announced = await AnnouncedAsync(member);

        var check = await AskAboutACountryAsync(await SignInAsync(phone), "MU", photo);
        (await AccountAsync(member, first)).Should().Be(Suspended, "asking changes nothing");

        object[] decisions = brings switch
        {
            "an approval" => [Approve],
            "a refusal" => [Refuse],
            "an approval and a withdrawal" => [Approve, Withdraw],
            _ => []
        };

        foreach (var decision in decisions)
        {
            await DecideAsync(check, decision);
            (await AccountAsync(member, first)).Should().Be(Suspended, "a decision about the check changes nothing");
        }

        (await AnnouncedAsync(member)).Should().Equal(announced, "nothing has changed yet");
        (await RecordedAsync(member, first)).Should().HaveCount(decisions.Length + 1)
            .And.OnlyContain(line => line.Contains("stays Suspended", StringComparison.Ordinal), "staff can see what waits");

        await SucceededAsync(await first.Client.PostAsJsonAsync(
            $"{Accounts}/{member}/reinstate", new { notes = "The reports were withdrawn." }, JsonOptions));

        (await AccountAsync(member, first)).State.Should().Be(afterwards);
        (await AnnouncedAsync(member)).Should().Equal([.. announced, $"Suspended to {afterwards}"]);
    }

    // ── Closed ───────────────────────────────────

    [Fact]
    public async Task A_check_decided_after_an_account_was_closed_does_not_reopen_it()
    {
        var newcomer = await NewcomerAsync();
        var check = await AskAboutACountryAsync(newcomer, "MU");

        var first = await StaffAsync("Admin");
        var second = await StaffAsync("Admin");
        await CloseAsync(newcomer.Id, first, second);

        await DecideAsync(check, Approve);

        (await AccountAsync(newcomer.Id, first)).State.Should().Be("Disabled");

        await ReopenAsync(newcomer.Id, first, second);

        (await AccountAsync(newcomer.Id, first)).State.Should().Be("LimitedAccess", "trust is earned again after a closure");
    }

    /// <summary>Trust does not hear of a closure, so an approval from before it still stands there.</summary>
    [Fact]
    public async Task A_reopened_account_is_verified_by_a_new_approval_and_by_nothing_else()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        var member = auth.User.Id;
        await DecideAsync(
            await AskAboutACountryAsync(SignedInAs(member, auth.Tokens.AccessToken), "MU"), Approve);

        var first = await StaffAsync("Admin");
        var second = await StaffAsync("Admin");
        (await AccountAsync(member, first)).State.Should().Be("Verified", "the starting point");
        await CloseAsync(member, first, second);
        await ReopenAsync(member, first, second);

        var person = await SignInAsync(phone);
        await DecideAsync(await AskAboutThemselvesAsync(person), Refuse);

        (await AccountAsync(member, first)).State.Should().Be("LimitedAccess", "a refusal gives nobody anything");

        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);

        (await AccountAsync(member, first)).State.Should().Be("Verified");
    }

    [Fact]
    public async Task Confirming_a_phone_number_does_not_reopen_a_closed_account()
    {
        var phone = await RegisterAsync();
        var code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification);

        var first = await StaffAsync("Admin");
        var second = await StaffAsync("Admin");
        var member = (await IdentityApiClient.ReadDataAsync<AdminMemberResponse>(
            await first.Client.GetAsync($"{Accounts}/lookup?term={Uri.EscapeDataString(phone)}"))).Id;
        await CloseAsync(member, first, second);

        var confirmed = await Api.VerifyPhoneAsync(new VerifyPhoneRequest
        {
            PhoneNumber = phone,
            Code = code,
            Platform = "Android",
            AppVersion = "1.0.0"
        });

        confirmed.StatusCode.Should().Be(HttpStatusCode.Forbidden, await confirmed.Content.ReadAsStringAsync());
        (await confirmed.Content.ReadAsStringAsync()).Should().ContainEquivalentOf("Identity.User.AccountDisabled");
        (await AccountAsync(member, first)).State.Should().Be("Disabled");
    }

    // ── What staff do ───────────────────────────────────

    private Task SuspendAsync(Guid member, Person first, Person second) =>
        CarryOutAsync($"{Accounts}/{member}/suspend", new { reasonCode = "FraudOrScam", reason = StaffNote }, first, second);

    private Task CloseAsync(Guid member, Person first, Person second) =>
        CarryOutAsync($"{Accounts}/{member}/disable", new { reasonCode = "Impersonation", reason = StaffNote }, first, second);

    private Task ReopenAsync(Guid member, Person first, Person second) =>
        CarryOutAsync(
            $"{Accounts}/{member}/reactivate",
            new { reasonCode = "Impersonation", note = "Appeal upheld: they are who they say they are." },
            first,
            second);

    /// <summary>One member of staff proposes it, and a second confirms it.</summary>
    private async Task CarryOutAsync(string route, object request, Person first, Person second)
    {
        var proposal = await IdentityApiClient.ReadDataAsync<AccountActionProposalResponse>(
            await first.Client.PostAsJsonAsync(route, request, JsonOptions));

        await SucceededAsync(await second.Client.PostAsJsonAsync(
            $"{Actions}/{proposal.Id}/confirm", new { note = "Read the reports. Agreed." }, JsonOptions));

        await Factory.DrainOutboxAsync();
    }

    // ── What is said about the account ───────────────────────────────────

    /// <summary>Where the account stands, and what the member is shown about why.</summary>
    private sealed record Account(string State, string? Note, string? ReasonCode);

    private static async Task<Account> AccountAsync(Guid member, Person reader)
    {
        var account = await IdentityApiClient.ReadDataAsync<AdminMemberResponse>(
            await reader.Client.GetAsync($"{Accounts}/{member}"));

        return new Account(account.AccessState, account.StatusReason, account.StatusReasonCode);
    }

    /// <summary>Trust's decisions in the account's security history, which staff and the member both read.</summary>
    private static async Task<List<string>> RecordedAsync(Guid member, Person reader)
    {
        var events = await IdentityApiClient.ReadDataAsync<List<SecurityEventResponse>>(
            await reader.Client.GetAsync($"{Accounts}/{member}/security-events"));

        return [.. events.Where(entry => entry.Type == "TrustDecisionApplied").Select(entry => entry.Description ?? "")];
    }

    /// <summary>
    /// Every change of the account that was announced. The member's notice, their open app and the audit are made
    /// from these. Notices cannot be counted instead, because a second one within the hour is not sent.
    /// </summary>
    private async Task<List<string>> AnnouncedAsync(Guid member)
    {
        var announced = await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.EventType.Contains(nameof(UserAccessStateChangedIntegrationEvent))
                && row.Payload.Contains(member.ToString()))
            .OrderBy(row => row.Sequence)
            .Select(row => row.Payload)
            .ToListAsync());

        return
        [
            .. announced
                .Select(payload => JsonSerializer.Deserialize<UserAccessStateChangedIntegrationEvent>(payload, JsonOptions)!)
                .Select(change => $"{change.FromState} to {change.ToState}")
        ];
    }

    /// <summary>The member, on a session of their own: staff ended the ones they had.</summary>
    private async Task<Person> SignInAsync(string phone)
    {
        using var client = Factory.CreateClient();

        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(
            await new IdentityApiClient(client).LoginAsync(
                new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));

        return SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
    }
}
