using System.Globalization;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using Diaspora.IntegrationTests.Recommendations;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What somebody is suggested while they are still joining, and once they have joined.
/// <para>
/// Jobs, homes and things for sale stay shut until a phone number is confirmed, so until then they come after
/// what can be read. Every member was treated that way for good until 23 Dec 2026: Recommendations waited for
/// an account state called "Active", and no state has that name.
/// </para>
/// <para>
/// Each step reads all three places that say how far somebody has got: their profile, their download and the
/// order of their page. A fix to one of them would leave the others wrong, and nobody would see it.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class SuggestionsWhileJoiningTests : TrustOutcomeTestBase
{
    private const string Suggestions = "/api/v1/recommendations";

    /// <summary>Where nobody else in these suites lives.</summary>
    private const string Country = "LS";

    private static readonly Standing StillJoining = new("PhoneVerificationPending", false, false, "");

    private static readonly Standing Joined = new(
        "LimitedAccess", true, true, "HousingListing Job MarketplaceListing");

    private readonly HashSet<Guid> _suggested = [];

    public SuggestionsWhileJoiningTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task What_somebody_can_open_moves_up_once_they_have_confirmed_a_phone_number()
    {
        await SuggestOneOfEachAsync();
        var phone = await RegisterAsync(countryOfResidence: Country);

        var newcomer = await SignInAsync(phone);
        await HearAsync(newcomer);
        await ShouldStandAsync(newcomer, StillJoining);

        var member = await ConfirmPhoneAsync(phone);
        await ShouldStandAsync(member, Joined);

        var check = await AskAboutThemselvesAsync(member);
        await Factory.DrainOutboxAsync();
        await ShouldStandAsync(member, Joined with { Account = "VerificationPending" });

        await SucceededAsync(await ApplyTrustDecisionAsync(member.Id, "UnderReview"));
        await ShouldStandAsync(member, Joined with { Account = "VerificationUnderReview" });

        await DecideAsync(check, Approve);
        await ShouldStandAsync(member, Joined with { Account = "Verified" });
    }

    /// <summary>
    /// Everybody who joined before this was fixed. The last thing recorded about them says that they have not
    /// finished, and most of them will never move again, so nothing will come to put it right.
    /// </summary>
    [Fact]
    public async Task Somebody_who_was_recorded_as_unfinished_has_joined_all_the_same()
    {
        await SuggestOneOfEachAsync();
        var member = await ConfirmPhoneAsync(await RegisterAsync(countryOfResidence: Country));
        await HearAsync(member);

        await RecordAsUnfinishedAsync(member);

        await ShouldStandAsync(member, Joined);
    }

    [Fact]
    public async Task Somebody_who_is_suspended_is_suggested_what_they_were_before()
    {
        await SuggestOneOfEachAsync();
        var phone = await RegisterAsync(countryOfResidence: Country);
        var member = await ConfirmPhoneAsync(phone);
        await HearAsync(member);

        await StopAsync(member, "Suspended");

        await ShouldStandAsync(await SignInAsync(phone), Joined with { Account = "Suspended" });
    }

    /// <summary>Neither can sign in to read their suggestions, so only what is held about them is left to ask.</summary>
    [Theory]
    [InlineData("Locked")]
    [InlineData("Disabled")]
    public async Task Somebody_whose_account_is_closed_to_them_is_not_still_joining(string state)
    {
        var member = await ConfirmPhoneAsync(await RegisterAsync(countryOfResidence: Country));
        await HearAsync(member);

        await StopAsync(member, state);
        await Factory.DrainOutboxAsync();

        (await AccountAsync(member)).Should().Be(state);
        (await DownloadSaysJoinedAsync(member)).Should().BeTrue();
    }

    // ── What is read ────────────────────────────────────────────────────────────────────────

    /// <summary>What a profile and a download say about joining, and what a page puts before the guide.</summary>
    private sealed record Standing(string Account, bool ProfileSaysJoined, bool DownloadSaysJoined, string BeforeTheGuide);

    /// <summary>Asked before Recommendations has heard of the last move, and again once it has.</summary>
    private async Task ShouldStandAsync(Person person, Standing expected)
    {
        (await StandingAsync(person)).Should().Be(expected, "nothing has to arrive before the answer is right");

        await HearAsync(person);

        (await StandingAsync(person)).Should().Be(expected, "and what arrives does not change it");
    }

    private async Task<Standing> StandingAsync(Person person)
    {
        var profile = await IdentityApiClient.ReadDataAsync<ProfileShape>(
            await person.Client.GetAsync($"{Suggestions}/profile"));

        return new Standing(
            await AccountAsync(person),
            profile.HasCompletedOnboarding,
            await DownloadSaysJoinedAsync(person),
            await BeforeTheGuideAsync(person));
    }

    /// <summary>
    /// By their categories, so that nothing else in the database is on the page. A first page cannot be asked
    /// that way: it is filled from everything there is.
    /// </summary>
    private async Task<string> BeforeTheGuideAsync(Person person)
    {
        var categories = string.Concat(_suggested.Select(id => $"&category={CategoryOf(id)}"));

        var page = await IdentityApiClient.ReadDataAsync<RecommendationPageShape>(
            await person.Client.GetAsync($"{Suggestions}/surface/HomeFeed?refresh=true{categories}"));

        page.IsColdStart.Should().BeFalse();
        page.Items.Select(item => item.TargetId).Should().BeEquivalentTo(
            _suggested, "what cannot be opened yet is put lower, and not left out");

        return string.Join(' ', page.Items
            .Select(item => item.TargetType)
            .TakeWhile(kind => kind != nameof(RecommendationTargetType.Guide))
            .Order(StringComparer.Ordinal));
    }

    private async Task<bool> DownloadSaysJoinedAsync(Person person)
    {
        var sections = await Factory.ExportModuleAsync("Recommendations", person.Id);

        return Convert.ToBoolean(
            sections.Records("what your suggestions are based on").Single()["hasCompletedOnboarding"],
            CultureInfo.InvariantCulture);
    }

    private async Task<string> AccountAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByIdAsync(UserId.From(person.Id));

        return user!.AccessState.Name;
    }

    // ── What happens ────────────────────────────────────────────────────────────────────────

    private async Task<Person> SignInAsync(string phone) =>
        await SignedInAsync(await Api.LoginAsync(
            new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));

    private async Task<Person> ConfirmPhoneAsync(string phone) =>
        await SignedInAsync(await Api.VerifyPhoneAsync(new VerifyPhoneRequest
        {
            PhoneNumber = phone,
            Code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification),
            Platform = "Android",
            AppVersion = "1.0.0"
        }));

    private async Task<Person> SignedInAsync(HttpResponseMessage response)
    {
        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(response);

        return SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
    }

    /// <summary>Delivers what has been announced, and makes a profile of it as the sweep would.</summary>
    private async Task HearAsync(Person person)
    {
        await Factory.DrainOutboxAsync();
        await SucceededAsync(await person.Client.PostAsync($"{Suggestions}/profile/refresh", content: null));
    }

    /// <summary>What every move of an account left behind until 23 Dec 2026, whatever the move was.</summary>
    private async Task RecordAsUnfinishedAsync(Person person)
    {
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISignalStore>().RecordAsync(new SignalDraft
            {
                UserId = UserId.From(person.Id),
                Kind = SignalKind.Onboarding,
                Source = SignalSource.Identity,
                Key = "incomplete"
            });

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await HearAsync(person);
    }

    /// <summary>Through the account itself, so that all three are stopped the same way.</summary>
    private async Task StopAsync(Person person, string state)
    {
        const string why = "Asked three buyers to pay outside the platform.";
        var now = DateTimeOffset.UtcNow;

        using var scope = Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = (await users.GetByIdAsync(UserId.From(person.Id)))!;

        var stopped = state switch
        {
            "Suspended" => user.Suspend(why, until: null, now),
            "Locked" => user.Lock(why, now),
            _ => user.Disable(why, now)
        };

        stopped.IsSuccess.Should().BeTrue();
        users.Update(user);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>
    /// An old guide, and a new job, home and item for sale that everybody likes and somebody vouches for. On
    /// merit the guide is last of the four, and it is first once the other three are put lower.
    /// </summary>
    private async Task SuggestOneOfEachAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var candidates = scope.ServiceProvider.GetRequiredService<IRecommendationCandidateRepository>();
        var now = DateTimeOffset.UtcNow;

        foreach (var kind in new[]
                 {
                     RecommendationTargetType.Guide,
                     RecommendationTargetType.Job,
                     RecommendationTargetType.HousingListing,
                     RecommendationTargetType.MarketplaceListing
                 })
        {
            var id = Guid.NewGuid();
            var onMerit = kind != RecommendationTargetType.Guide;
            var candidate = await candidates.GetOrProjectAsync(kind, id, "Tests", $"One {kind}", CancellationToken.None);

            // An owner and a category each, because a page takes only a few from any one of them.
            candidate.Attribute(UserId.New());
            candidate.Describe(categoryKey: CategoryOf(id));
            candidate.Place(Country);

            if (onMerit)
            {
                candidate.Vouch(true);
            }

            candidate.Rate(onMerit ? 1m : 0.5m, onMerit ? 1m : 0m, onMerit ? 1_000 : 0);
            candidate.Restrict(CandidateVisibility.Public);

            var published = onMerit ? now : now.AddYears(-3);
            candidate.Schedule(published, published);

            candidates.Update(candidate);
            _suggested.Add(id);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static string CategoryOf(Guid suggested) => $"only-{suggested:N}";
}
