using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Financial.V1.Giving;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Infrastructure.Hosting;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// An organisation that takes no money for now has fundraisers that take none either, and they start again with it
/// (1 Jan 2027). What was given stays where it is, and whoever runs them can still settle it.
/// </summary>
[Collection(FinanceCollection.Name)]
public sealed class FundraisersRestWithTheirOrganizationTests : CampaignTestBase<CustomWebApplicationFactory>
{
    private const string Organizations = $"{CommunityLife}/organizations";
    private const string Fundraisers = $"{Communities}/campaigns";

    public FundraisersRestWithTheirOrganizationTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("archived")]
    [InlineData("deleted")]
    [InlineData("hidden by a moderator")]
    public async Task They_take_no_gifts_while_it_is_away_and_start_again_with_it(string how)
    {
        var organization = await OrganizationAsync();
        var fundraiser = await FundraiserAsync(organization);
        var supporter = await SignedInMemberAsync();
        var promised = await GiftAsync(fundraiser);
        var before = await ShownAsync(fundraiser);

        var comeBack = await TakeAwayAsync(organization, how);
        ActAs(supporter.Token);

        var page = await ShownAsync(fundraiser);
        page.CanDonate.Should().BeFalse();
        page.Status.Should().Be("Paused", "a page without a way to give says why");
        page.Words.Should().Be(before.Words, "its name, its story and its pictures are still the organisation's");
        (await InTheListAsync(fundraiser)).Should().Be((false, "Paused"));
        (await IsAmongTheCausesAsync(fundraiser)).Should().BeFalse();
        (await CanBeGivenThingsForAsync(fundraiser)).Should().BeFalse();
        await ShouldBeRefusedAsync(await PostDonationAsync(fundraiser.Cause, 10m));
        await ShouldBeRefusedAsync(await PayAsync(promised));

        await comeBack();
        ActAs(supporter.Token);

        var back = await ShownAsync(fundraiser);
        back.Should().Be(before, "nothing was switched, so nothing has to be switched back");
        (await InTheListAsync(fundraiser)).Should().Be((true, before.Status));
        (await IsAmongTheCausesAsync(fundraiser)).Should().BeTrue();
        (await CanBeGivenThingsForAsync(fundraiser)).Should().BeTrue();
        (await PayAsync(promised)).StatusCode.Should().Be(HttpStatusCode.OK);
        await DonateAsync(fundraiser.Cause, 10m);
    }

    /// <summary>A gift can be paid days after it was offered, and the fundraiser can have paused since.</summary>
    [Fact]
    public async Task A_gift_waits_for_any_fundraiser_that_paused_before_it_was_paid()
    {
        var fundraiser = await FundraiserAsync(organization: null);
        var runsIt = HttpClient.DefaultRequestHeaders.Authorization!.Parameter!;
        var supporter = await SignedInMemberAsync();
        var promised = await GiftAsync(fundraiser);

        ActAs(runsIt);
        await OkAsync(await TransitionAsync(fundraiser.Id, "pause"));
        ActAs(supporter.Token);
        await ShouldBeRefusedAsync(await PayAsync(promised));

        ActAs(runsIt);
        await OkAsync(await TransitionAsync(fundraiser.Id, "resume"));
        ActAs(supporter.Token);
        (await PayAsync(promised)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Everybody_elses_go_on()
    {
        var organization = await OrganizationAsync();
        await FundraiserAsync(organization);
        var another = await FundraiserAsync(await OrganizationAsync());
        var ofAMember = await FundraiserAsync(organization: null);

        await TakeAwayAsync(organization, "archived");
        await SignedInMemberAsync();

        foreach (var fundraiser in new[] { another, ofAMember })
        {
            (await ShownAsync(fundraiser)).CanDonate.Should().BeTrue();
            (await InTheListAsync(fundraiser)).CanDonate.Should().BeTrue();
            (await IsAmongTheCausesAsync(fundraiser)).Should().BeTrue();
            await DonateAsync(fundraiser.Cause, 10m);
        }
    }

    /// <summary>The supporter's card is left alone for that time, and their promise is not ended for them.</summary>
    [Fact]
    public async Task A_monthly_gift_leaves_those_months_out()
    {
        var organization = await OrganizationAsync();
        var fundraiser = await FundraiserAsync(organization);
        var supporter = await SignedInMemberAsync();
        (await PostDonationAsync(fundraiser.Cause, 5m, recurring: 1)).StatusCode.Should().Be(HttpStatusCode.OK);
        var promised = await MonthlyGiftAsync();

        var comeBack = await TakeAwayAsync(organization, "archived");
        await ChargeWhatIsDueAsync(promised);

        ActAs(supporter.Token);
        var leftOut = await MonthlyGiftAsync();
        leftOut.ChargeCount.Should().Be(0);
        leftOut.ConsecutiveFailures.Should().Be(0, "nothing was asked of their card");
        leftOut.Status.Should().Be("Active");
        leftOut.NextChargeAt.Should().BeAfter(promised.NextChargeAt.AddDays(27), "it is the next month's turn");

        await comeBack();
        await ChargeWhatIsDueAsync(leftOut);

        ActAs(supporter.Token);
        (await MonthlyGiftAsync()).ChargeCount.Should().Be(1);
    }

    [Fact]
    public async Task Whoever_runs_them_settles_what_was_given_and_closes_them_while_it_is_away()
    {
        var organization = await OrganizationAsync();
        var fundraiser = await FundraiserAsync(organization);
        await SignedInMemberAsync();
        await DonateAsync(fundraiser.Cause, 25m);

        await TakeAwayAsync(organization, "archived");
        ActAs(organization.Owner);

        var mine = await ReadDataAsync<CampaignShape>(await EditAsync(fundraiser.Id, "Help Ada travel home soon"));
        mine.CanDonate.Should().BeFalse("what they did answers with the page that everybody reads");
        mine.Status.Should().Be("Paused");
        mine.CanManage.Should().BeTrue();
        mine.AvailableTransitions.Should().Contain("Closed").And.NotContain(["Active", "Paused"]);
        mine.Progress.Raised.Amount.Should().Be(25m);

        await SpendAsync(fundraiser, 25m);
        var closed = await ReadDataAsync<CampaignShape>(await TransitionAsync(fundraiser.Id, "close"));
        closed.Status.Should().Be("Closed");
    }

    /// <summary>Nobody can open a deleted organisation, so nobody could settle the money in it afterwards.</summary>
    [Fact]
    public async Task It_is_not_deleted_while_a_fundraiser_of_it_holds_money()
    {
        var organization = await OrganizationAsync();
        var fundraiser = await FundraiserAsync(organization);
        await SignedInMemberAsync();
        await DonateAsync(fundraiser.Cause, 25m);

        ActAs(organization.Owner);
        var refused = await HttpClient.DeleteAsync(Address($"{Organizations}/{organization.Id}"));

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        problem.GetProperty("code").GetString().Should().Be("community-life.organization.unsettled");
        problem.GetProperty("detail").GetString().Should().Be(
            "Your organisation’s fundraiser “Help Ada travel home” still holds 25.00 GBP in donations. Settle the money and close it first.");
        (await HttpClient.GetAsync(Address($"{Organizations}/{organization.Id}"))).StatusCode
            .Should().Be(HttpStatusCode.OK, "nothing of it changed");

        await SpendAsync(fundraiser, 25m);
        await DeletedAsync(organization);
    }

    /// <summary>A fundraiser that Diaspora suspended is off every page, and the money in it is not.</summary>
    [Fact]
    public async Task Nor_while_the_money_is_in_one_that_was_taken_down()
    {
        var organization = await OrganizationAsync();
        var fundraiser = await FundraiserAsync(organization);
        await SignedInMemberAsync();
        await DonateAsync(fundraiser.Cause, 25m);
        await HideAsync("fundraiser", fundraiser.Id);

        ActAs(organization.Owner);

        (await HttpClient.DeleteAsync(Address($"{Organizations}/{organization.Id}"))).StatusCode
            .Should().Be(HttpStatusCode.Conflict);
    }

    // ── What happens to an organisation ─────────────────────────────────────────────────────────────

    /// <summary>Takes it away, and answers how it comes back.</summary>
    private async Task<Func<Task>> TakeAwayAsync(Body organization, string how)
    {
        var page = $"{Organizations}/{organization.Id}";

        switch (how)
        {
            case "archived":
                ActAs(organization.Owner);
                await OkAsync(await HttpClient.PostAsync(Address($"{page}/archive"), content: null));
                break;

            case "deleted":
                await DeletedAsync(organization);
                break;

            default:
                var item = await HideAsync("organization", organization.Id);

                return async () =>
                {
                    ActAs(organization.Owner);
                    await OkAsync(await RequestCaseReviewAsync(item));
                    await SignInAsRoleAsync("Moderator");
                    await AssignCaseAsync(item);
                    await OkAsync(await DecideCaseAsync(item, "Restore", "Other", "They showed that the dues are genuine."));
                };
        }

        return async () =>
        {
            ActAs(organization.Owner);
            await OkAsync(await HttpClient.PostAsync(Address($"{page}/restore"), content: null));
        };
    }

    private async Task DeletedAsync(Body organization)
    {
        ActAs(organization.Owner);
        await OkAsync(await HttpClient.DeleteAsync(Address($"{Organizations}/{organization.Id}")));
    }

    private async Task<Guid> HideAsync(string kind, Guid id)
    {
        const string why = "Somebody reported that it is not what it says.";

        await SignInAsRoleAsync("Moderator");
        var item = (await OkAsync(await HttpClient.PostAsJsonAsync(
                Address($"{Trust}/moderation/cases"),
                new { contentType = kind, contentId = id, reasonCode = "FraudOrScam", note = why })))
            .GetProperty("itemId").GetGuid();
        await AssignCaseAsync(item);
        await OkAsync(await DecideCaseAsync(item, "HidePendingReview", "FraudOrScam", why));

        return item;
    }

    // ── A fundraiser, as somebody who may give reads it ─────────────────────────────────────────────

    private async Task<Shown> ShownAsync(Fundraiser fundraiser)
    {
        var page = await OkAsync(await HttpClient.GetAsync(Address($"{Fundraisers}/{fundraiser.Id}")));

        return new Shown(
            page.GetProperty("canDonate").GetBoolean(),
            page.GetProperty("status").GetString()!,
            string.Join(" · ", new[] { "title", "organizerName", "summary", "story" }
                .Select(name => page.GetProperty(name).GetString())));
    }

    private async Task<(bool CanDonate, string Status)> InTheListAsync(Fundraiser fundraiser)
    {
        var path = fundraiser.Organization is { } organization
            ? $"{Fundraisers}?organizationId={organization}&take=50"
            : $"{Fundraisers}?take=50";
        var listed = (await ReadDataAsync<PageShape<CampaignShape>>(await HttpClient.GetAsync(Address(path))))
            .Items.Single(item => item.CampaignId == fundraiser.Id);

        return (listed.CanDonate, listed.Status);
    }

    private async Task<bool> IsAmongTheCausesAsync(Fundraiser fundraiser) =>
        (await OkAsync(await HttpClient.GetAsync(Address($"{Financial}/donations/causes")))).EnumerateArray()
        .Any(cause => cause.GetProperty("code").GetString() == fundraiser.Cause);

    /// <summary>What the marketplace asks before somebody gives a thing away for a cause.</summary>
    private async Task<bool> CanBeGivenThingsForAsync(Fundraiser fundraiser)
    {
        using var scope = Factory.Services.CreateScope();

        var cause = await scope.ServiceProvider
            .GetRequiredService<Diaspora.Modules.Financial.Domain.Giving.IDonationCauseRepository>()
            .FindByCodeAsync(fundraiser.Cause);

        return (await scope.ServiceProvider.GetRequiredService<IDonationCauseDirectory>()
            .FindAsync(cause!.Id.Value))!.IsActive;
    }

    // ── Giving ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A gift that is offered and not paid yet: its payment.</summary>
    private async Task<Guid> GiftAsync(Fundraiser fundraiser) =>
        (await OkAsync(await PostDonationAsync(fundraiser.Cause, 10m)))
        .GetProperty("payment").GetProperty("paymentIntentId").GetGuid();

    private Task<HttpResponseMessage> PayAsync(Guid payment) =>
        HttpClient.PostAsJsonAsync(Address($"{Financial}/payment-intents/{payment}/authorize"), new { });

    private static async Task ShouldBeRefusedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
        body.Should().Contain("financial.cause.inactive");
    }

    private async Task<MonthlyGift> MonthlyGiftAsync() =>
        (await ReadDataAsync<List<MonthlyGift>>(
            await HttpClient.GetAsync(Address($"{Financial}/donations/recurring/me")))).Single();

    /// <summary>One pass of the monthly gifts, as on the day this one falls due.</summary>
    private Task<int> ChargeWhatIsDueAsync(MonthlyGift gift) =>
        Factory.Services.GetServices<IHostedService>().OfType<RecurringDonationSweep>().Single()
            .RunOnceAsync(gift.NextChargeAt.AddSeconds(1));

    private async Task SpendAsync(Fundraiser fundraiser, decimal amount) =>
        await OkAsync(await HttpClient.PutAsJsonAsync(
            Address($"{Fundraisers}/{fundraiser.Id}/fund-usage"),
            new { lines = new[] { new { label = "The flight", allocated = amount, spent = amount } } }));

    // ── Who and what there is ───────────────────────────────────────────────────────────────────────

    private async Task<Body> OrganizationAsync()
    {
        var owner = await SignedInMemberAsync();
        var organization = (await OkAsync(await HttpClient.PostAsJsonAsync(Address(Organizations), new
        {
            name = $"Association {Guid.NewGuid():N}",
            summary = "People who look after each other.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            mission = "To look after each other.",
            membershipPolicy = "Open"
        }))).GetProperty("organizationId").GetGuid();
        await OkAsync(await HttpClient.PostAsync(Address($"{Organizations}/{organization}/publish"), content: null));

        return new Body(organization, owner.Token);
    }

    private async Task<Fundraiser> FundraiserAsync(Body? organization)
    {
        ActAs(organization?.Owner ?? (await SignedInMemberAsync()).Token);

        var id = (await OkAsync(await PostCampaignAsync(organizationId: organization?.Id)))
            .GetProperty("campaignId").GetGuid();
        await OkAsync(await TransitionAsync(id, "submit"));
        var cause = (await OkAsync(await TransitionAsync(id, "publish"))).GetProperty("causeCode").GetString()!;

        return new Fundraiser(id, cause, organization?.Id);
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Created], body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }

    private static Uri Address(string path) => new(path, UriKind.Relative);

    private sealed record Body(Guid Id, string Owner);

    private sealed record Fundraiser(Guid Id, string Cause, Guid? Organization);

    private sealed record Shown(bool CanDonate, string Status, string Words);

    private sealed record MonthlyGift(
        string Status, DateTimeOffset NextChargeAt, int ConsecutiveFailures, int ChargeCount);
}
