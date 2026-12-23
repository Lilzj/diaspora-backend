using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Users;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What one answer about a check does to the person who asked for it.
/// <para>
/// Until 22 Dec 2026 every withdrawal dropped them to limited access and restricted their money. A landlord
/// whose company check was withdrawn stopped being a verified member, although nobody had questioned who they
/// are, and so did somebody verified in two countries who lost one. Now only losing the last check about the
/// person does.
/// </para>
/// <para>
/// A refusal follows the same rule since 23 Dec 2026, and an approval verifies them wherever they stand, so
/// somebody who was dropped can be brought back by an approval that still stands.
/// </para>
/// <para>
/// Every test reads the four places that hold an opinion about the person, because a fix to one of them leaves
/// somebody verified on one screen and not on the next.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class MemberVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Verifications = "/api/v1/trust/verifications";

    private static readonly Standing Verified = new(
        "Verified", TrustTier.Verified, FinancialAccountStatus.Active, "verified");

    private static readonly Standing Dropped = new(
        "LimitedAccess", TrustTier.Provisional, FinancialAccountStatus.Restricted, "unverified");

    public MemberVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── A check on something they run ───────────────────────────────────

    [Theory]
    [InlineData("Business")]
    [InlineData("Organization")]
    public async Task Withdrawing_a_check_on_something_they_run_leaves_the_person_verified(string kind)
    {
        var person = await NewcomerAsync();
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);
        (await StandingAsync(person)).Should().Be(Verified, "the starting point");

        var check = await AskAboutSomethingTheyRunAsync(person, kind);
        await DecideAsync(check, Approve);
        await DecideAsync(check, Withdraw);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    // ── One of two checks on themselves ───────────────────────────────────

    [Fact]
    public async Task Withdrawing_one_of_two_checks_on_the_person_leaves_them_verified()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(await AskAboutACountryAsync(person, "MU"), Approve);

        await DecideAsync(passport, Withdraw);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    /// <summary>
    /// Two checks of one kind. The profile records what somebody holds by kind, so this lost them Trust's own
    /// tier as well, and Community reads that one.
    /// </summary>
    [Fact]
    public async Task Withdrawing_one_of_two_countries_leaves_the_person_verified()
    {
        var person = await NewcomerAsync();
        var mauritius = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(mauritius, Approve);
        await DecideAsync(await AskAboutACountryAsync(person, "CA"), Approve);

        await DecideAsync(mauritius, Withdraw);

        (await StandingAsync(person)).Should().Be(Verified);
        (await VerifiedCountriesAsync(person)).Should().Equal(
            ["CA"], "the country that was withdrawn is still gone");
    }

    // ── The last one ───────────────────────────────────

    /// <summary>A check on their business stands throughout, and says nothing about who they are.</summary>
    [Fact]
    public async Task Withdrawing_the_only_check_on_the_person_still_drops_them()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(await AskAboutSomethingTheyRunAsync(person, "Business"), Approve);

        await DecideAsync(passport, Withdraw);

        (await StandingAsync(person)).Should().Be(Dropped);
    }

    /// <summary>The way back, for somebody dropped rightly and for anybody dropped before this was fixed.</summary>
    [Fact]
    public async Task Passing_a_new_check_gives_the_person_back_what_they_lost()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(passport, Withdraw);
        (await StandingAsync(person)).Should().Be(Dropped, "the starting point");

        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    // ── A refusal ───────────────────────────────────

    [Fact]
    public async Task Refusing_a_second_check_leaves_the_person_verified()
    {
        var person = await NewcomerAsync();
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);

        await DecideAsync(await AskAboutACountryAsync(person, "MU"), Refuse);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    /// <summary>
    /// The refusal cannot simply be kept from the account because another check stands: they are waiting for it.
    /// </summary>
    [Fact]
    public async Task Somebody_waiting_hears_a_refusal_although_another_check_stands()
    {
        var person = await NewcomerAsync();
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);
        await DropAsync(person);

        var asked = await AskAboutACountryAsync(person, "MU");
        (await AccessAsync(person)).Should().Be("VerificationPending", "the starting point");

        await DecideAsync(asked, Refuse);

        (await AccessAsync(person)).Should().Be("LimitedAccess");
    }

    [Theory]
    [InlineData("the refusal")]
    [InlineData("the approval")]
    public async Task One_approval_verifies_somebody_with_two_checks_in_review(string first)
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        var country = await AskAboutACountryAsync(person, "MU");

        if (first == "the refusal")
        {
            await DecideAsync(country, Refuse);
            await DecideAsync(passport, Approve);
        }
        else
        {
            await DecideAsync(passport, Approve);
            await DecideAsync(country, Refuse);
        }

        (await StandingAsync(person)).Should().Be(Verified);
    }

    // ── Bringing somebody back ───────────────────────────────────

    [Fact]
    public async Task Upholding_an_appeal_gives_back_what_the_withdrawal_took()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(passport, Withdraw);
        (await StandingAsync(person)).Should().Be(Dropped, "the starting point");

        await UpholdAppealAsync(person, passport);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    [Fact]
    public async Task Staff_bring_somebody_back_with_an_approval_that_still_stands()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DropAsync(person);

        (await ReapplyAsync(passport)).Should().Be(HttpStatusCode.OK);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    [Fact]
    public async Task An_approval_that_has_run_out_brings_nobody_back()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DropAsync(person);
        await RunOutAsync(passport);

        (await ReapplyAsync(passport)).Should().Be(HttpStatusCode.Conflict);

        (await AccessAsync(person)).Should().Be("LimitedAccess");
    }

    private async Task UpholdAppealAsync(Person person, Guid verificationId)
    {
        var filed = await person.Client.PostAsJsonAsync(
            "/api/v1/trust/appeals",
            new
            {
                type = "Verification",
                targetId = verificationId.ToString(),
                reason = "The register was out of date, and has been corrected since."
            },
            JsonOptions);
        await SucceededAsync(filed);

        using var appeal = JsonDocument.Parse(await filed.Content.ReadAsStringAsync());
        var appealId = appeal.RootElement.GetProperty("data").GetProperty("appealId").GetGuid();

        // Somebody other than the reviewer who withdrew the check, who may not decide the appeal against it.
        await SucceededAsync(await (await StaffAsync()).Client.PostAsJsonAsync(
            $"/api/v1/trust/appeals/{appealId}/review",
            new { decision = "Approve", explanation = "The register confirms them now." },
            JsonOptions));

        await Factory.DrainOutboxAsync();
    }

    private async Task<HttpStatusCode> ReapplyAsync(Guid verificationId)
    {
        var response = await (await StaffAsync()).Client.PostAsync(
            $"{Verifications}/{verificationId}/reapply-outcome", content: null);

        await Factory.DrainOutboxAsync();

        return response.StatusCode;
    }

    /// <summary>Leaves the account at limited access although a check still stands, which no decision does now.</summary>
    private async Task DropAsync(Person person)
    {
        var id = UserId.From(person.Id);

        using var scope = Factory.Services.CreateScope();

        var dropped = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<User>()
            .Where(user => user.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.AccessState, AccessState.LimitedAccess));

        dropped.Should().Be(1);
    }

    /// <summary>Puts the end of an approval behind us, without anybody having acted on it yet.</summary>
    private async Task RunOutAsync(Guid verificationId)
    {
        var id = VerificationRequestId.From(verificationId);

        using var scope = Factory.Services.CreateScope();

        var ended = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<VerificationRequest>()
            .Where(request => request.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                request => request.ExpiresAt, (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(-1)));

        ended.Should().Be(1);
    }

    // ── What the platform says about a person ───────────────────────────────────

    /// <summary>Identity's access state, Trust's tier, their money, and what they may be recommended.</summary>
    private sealed record Standing(string Access, TrustTier Tier, FinancialAccountStatus Money, string? Recommended);

    private static async Task<string> AccessAsync(Person person) =>
        (await IdentityApiClient.ReadDataAsync<AccessStateResponse>(
            await new IdentityApiClient(person.Client).GetAccessStateAsync())).State;

    private async Task<Standing> StandingAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var profile = await services.GetRequiredService<ITrustProfileRepository>()
            .GetByUserReadOnlyAsync(UserId.From(person.Id));

        var account = await services.GetRequiredService<IFinancialAccountRepository>()
            .FindByOwnerAsync(person.Id, FinancialAccountType.Personal);

        var signals = await services.GetRequiredService<ISignalStore>()
            .ReadRecentAsync(UserId.From(person.Id), 100);

        return new Standing(
            await AccessAsync(person),
            profile!.Tier,
            account!.Status,
            signals.FirstOrDefault(signal => signal.Kind == SignalKind.Verification)?.Key);
    }

    private async Task<IReadOnlyList<string>> VerifiedCountriesAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();

        var profile = await scope.ServiceProvider.GetRequiredService<ITrustProfileRepository>()
            .GetByUserReadOnlyAsync(UserId.From(person.Id));

        return [.. profile!.Countries.Where(country => country.IsVerified).Select(country => country.CountryCode)];
    }

    // ── Asking ───────────────────────────────────

    private static Task<Guid> AskAboutSomethingTheyRunAsync(Person person, string type) =>
        AskAsync(person, Verifications, new
        {
            type,
            documents = new[] { new { documentType = "BusinessRegistration", documentReference = Media() } }
        });
}
