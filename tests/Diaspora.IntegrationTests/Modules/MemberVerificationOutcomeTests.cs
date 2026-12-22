using System.Net.Http.Headers;
using System.Net.Http.Json;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What withdrawing one check does to the person who asked for it.
/// <para>
/// Until 22 Dec 2026 every withdrawal dropped them to limited access and restricted their money. A landlord
/// whose company check was withdrawn stopped being a verified member, although nobody had questioned who they
/// are, and so did somebody verified in two countries who lost one. Now only losing the last check about the
/// person does.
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

    // ── What the platform says about a person ───────────────────────────────────

    /// <summary>Identity's access state, Trust's tier, their money, and what they may be recommended.</summary>
    private sealed record Standing(string Access, TrustTier Tier, FinancialAccountStatus Money, string? Recommended);

    private async Task<Standing> StandingAsync(Person person)
    {
        var access = await IdentityApiClient.ReadDataAsync<AccessStateResponse>(
            await new IdentityApiClient(person.Client).GetAccessStateAsync());

        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var profile = await services.GetRequiredService<ITrustProfileRepository>()
            .GetByUserReadOnlyAsync(UserId.From(person.Id));

        var account = await services.GetRequiredService<IFinancialAccountRepository>()
            .FindByOwnerAsync(person.Id, FinancialAccountType.Personal);

        var signals = await services.GetRequiredService<ISignalStore>()
            .ReadRecentAsync(UserId.From(person.Id), 100);

        return new Standing(
            access.State,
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

    /// <summary>Somebody who has confirmed a phone number and nothing else, so only Trust can verify them.</summary>
    private async Task<Person> NewcomerAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private static Task<Guid> AskAboutThemselvesAsync(Person person) =>
        AskAsync(person, $"{Verifications}/identity", new
        {
            documentType = "Passport",
            issueCountry = "NG",
            documentReference = Media(),
            selfieReference = Media()
        });

    private static Task<Guid> AskAboutACountryAsync(Person person, string countryCode) =>
        AskAsync(person, $"{Verifications}/country", new
        {
            countryCode,
            documentType = "UtilityBill",
            documentReference = Media(),
            arrivalDate = new DateOnly(2020, 3, 1)
        });

    private static Task<Guid> AskAboutSomethingTheyRunAsync(Person person, string type) =>
        AskAsync(person, Verifications, new
        {
            type,
            documents = new[] { new { documentType = "BusinessRegistration", documentReference = Media() } }
        });

    private static async Task<Guid> AskAsync(Person person, string route, object request) =>
        (await IdentityApiClient.ReadDataAsync<Asked>(
            await person.Client.PostAsJsonAsync(route, request, JsonOptions))).VerificationId;

    private static string Media() => $"media:{Guid.NewGuid()}";

    private sealed record Asked
    {
        public Guid VerificationId { get; init; }
    }
}
