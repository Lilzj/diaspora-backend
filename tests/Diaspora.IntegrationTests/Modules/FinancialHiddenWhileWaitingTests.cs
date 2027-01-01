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
/// People gave to a fundraiser, so the erasure keeps it in public and takes the member who ran it off it: their
/// name and their pictures. It reads that way from the moment they ask for their account to be deleted, because
/// they are told it is hidden straight away (23 Dec 2026), and nobody gives to it from then on.
/// </summary>
[Collection(FinanceCollection.Name)]
public sealed class FinancialHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Fundraisers = "/api/v1/communities/campaigns";
    private const string Money = "/api/v1/financial";

    private static readonly TestStreet Street = new(-4.6302, 55.4640);

    public FinancialHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_fundraiser_stays_without_the_name_and_the_pictures_of_whoever_runs_it()
    {
        var organizer = await PayingMemberAsync();
        var reader = await PayingMemberAsync();

        var picture = (await PictureAsync(organizer)).ToString();
        var told = (await PictureAsync(organizer)).ToString();
        var fundraiser = await FundraiserAsync(organizer, picture);
        await PostAsync(organizer, $"{Fundraisers}/{fundraiser}/updates", new
        {
            title = "The first week",
            body = "Thank you all.",
            mediaReferences = new[] { told }
        });

        var page = $"{Fundraisers}/{fundraiser}";
        var before = await GetAsync(reader.Client, page);
        var name = before.GetProperty("organizerName").GetString()!;
        var code = before.GetProperty("causeCode").GetString()!;
        var causes = $"{Money}/donations/causes?countryCode={Country}";
        var cause = (await GetAsync(reader.Client, causes)).EnumerateArray()
            .Single(one => one.GetProperty("code").GetString() == code).GetProperty("causeId").GetGuid();

        async Task<JsonElement> InTheListAsync() =>
            (await GetAsync(reader.Client, $"{Fundraisers}?countryCode={Country}&take=50"))
            .GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("campaignId").GetGuid() == fundraiser);
        static int Has(JsonElement part, string words) =>
            part.GetRawText().Contains(words, StringComparison.Ordinal) ? 1 : 0;
        static int TakesGifts(JsonElement part) => part.GetProperty("canDonate").GetBoolean() ? 1 : 0;

        await HiddenWhileWaitingAsync(organizer, new Dictionary<string, Func<Task<int>>>
        {
            ["the name on its page"] = Says(reader.Client, page, name),
            ["the picture on its page"] = Says(reader.Client, page, picture),
            ["the name in the list"] = async () => Has(await InTheListAsync(), name),
            ["the picture in the list"] = async () => Has(await InTheListAsync(), picture),
            ["a gift, on its page"] = async () => TakesGifts(await GetAsync(reader.Client, page)),
            ["a gift, in the list"] = async () => TakesGifts(await InTheListAsync()),
            ["it, among what one can give to"] = Says(reader.Client, causes, code),
            ["something given away for it"] = () => AskAsync<IDonationCauseDirectory, int>(
                async directory => (await directory.FindAsync(cause))!.IsActive ? 1 : 0),
            ["the name on what they told the supporters"] = Says(reader.Client, $"{page}/updates", name),
            ["the picture on what they told the supporters"] = Says(reader.Client, $"{page}/updates", told),
            ["the picture itself"] = Shows(reader, picture),
            ["the picture they told the supporters with"] = Shows(reader, told)
        });

        await AskToBeDeletedAsync(organizer);

        var open = await GetAsync(reader.Client, page);
        open.GetProperty("story").GetString().Should().Be("The whole story, at length.", "people gave to it");
        open.GetProperty("status").GetString().Should().Be("Paused", "a page without a way to give says why");
        (await InTheListAsync()).GetProperty("status").GetString().Should().Be("Paused");
        (await Says(reader.Client, $"{page}/updates", "Thank you all.")()).Should().Be(1);

        var toStaff = await GetAsync((await StaffAsync()).Client, page);
        toStaff.GetProperty("organizerName").GetString().Should().Be(name, "a report can still be looked into");
        toStaff.GetProperty("status").GetString().Should().Be(before.GetProperty("status").GetString());
        TakesGifts(toStaff).Should().Be(0, "nobody can give to it, whoever reads");
    }

    /// <summary>
    /// A fundraiser that holds money puts a deletion off, so gifts from strangers could keep somebody from ever
    /// leaving. A monthly one is not ended, because whoever runs the fundraiser may be back: it leaves out what
    /// falls due in the meantime.
    /// </summary>
    [Fact]
    public async Task Nobody_gives_to_it_while_they_wait_and_a_monthly_gift_leaves_those_months_out()
    {
        var organizer = await PayingMemberAsync();
        var supporter = await PayingMemberAsync();

        var fundraiser = await FundraiserAsync(organizer, Words("picture-"));
        await DataAsync(await OfferAsync(supporter, fundraiser, everyMonths: 1));

        await AskToBeDeletedAsync(organizer);

        var refused = await OfferAsync(supporter, fundraiser);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("financial.cause.inactive");

        var promised = await MonthlyGiftAsync(supporter);
        await ChargeWhatIsDueAsync(promised);

        var leftOut = await MonthlyGiftAsync(supporter);
        ShouldHaveLeftAMonthOut(promised, leftOut);

        await SignInAgainAsync(organizer);

        (await OfferAsync(supporter, fundraiser)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ChargeWhatIsDueAsync(leftOut);
        (await MonthlyGiftAsync(supporter)).GetProperty("chargeCount").GetInt32().Should().Be(1);
    }

    /// <summary>Their card is left alone from the moment they ask, and nothing is ended: they may be back.</summary>
    [Fact]
    public async Task A_monthly_gift_of_their_own_leaves_those_months_out_too()
    {
        var organizer = await PayingMemberAsync();
        var supporter = await PayingMemberAsync();

        await DataAsync(await OfferAsync(
            supporter, await FundraiserAsync(organizer, Words("picture-")), everyMonths: 1));
        var promised = await MonthlyGiftAsync(supporter);

        await AskToBeDeletedAsync(supporter);
        await ChargeWhatIsDueAsync(promised);
        await SignInAgainAsync(supporter);

        ShouldHaveLeftAMonthOut(promised, await MonthlyGiftAsync(supporter));
    }

    /// <summary>The money and the name are the organization's, and others in it still run the fundraiser.</summary>
    [Fact]
    public async Task One_they_run_for_an_organization_of_others_goes_on()
    {
        var owner = await MemberAsync();
        var organizer = await PayingMemberAsync();
        var supporter = await PayingMemberAsync();

        var words = Words("lifeboat");
        var organization = await OrganizationAsync(owner, words, Street);
        await JoinOrganizationAsync(organizer, organization, owner, "Administrator");

        var picture = (await PictureAsync(organizer)).ToString();
        var fundraiser = await FundraiserAsync(organizer, picture, organization);
        var page = $"{Fundraisers}/{fundraiser}";
        var before = await GetAsync(supporter.Client, page);

        await AskToBeDeletedAsync(organizer);

        var after = await GetAsync(supporter.Client, page);
        after.GetProperty("organizerName").GetString().Should().Be(words);
        after.GetProperty("coverImage").GetString().Should().Be(picture);
        (await Shows(supporter, picture)()).Should().Be(1);
        after.GetProperty("status").GetString().Should().Be(before.GetProperty("status").GetString());
        after.GetProperty("canDonate").GetBoolean().Should().BeTrue();
        (await OfferAsync(supporter, fundraiser)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>With nobody else in it, the organization closes with them, and its fundraiser takes no gifts either.</summary>
    [Fact]
    public async Task One_of_an_organization_that_closes_with_them_waits_too()
    {
        var owner = await PayingMemberAsync();
        var supporter = await PayingMemberAsync();

        var fundraiser = await FundraiserAsync(
            owner, Words("picture-"), await OrganizationAsync(owner, Words("lifeboat"), Street));

        (await OfferAsync(supporter, fundraiser)).StatusCode.Should().Be(HttpStatusCode.OK);

        await AskToBeDeletedAsync(owner);

        (await GetAsync(supporter.Client, $"{Fundraisers}/{fundraiser}")).GetProperty("status").GetString()
            .Should().Be("Paused");
        (await OfferAsync(supporter, fundraiser)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await SignInAgainAsync(owner);

        (await OfferAsync(supporter, fundraiser)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>The gift is the fundraiser's record. What somebody wrote with it is theirs.</summary>
    [Fact]
    public async Task What_a_supporter_wrote_goes_with_them_and_their_gift_stays()
    {
        var organizer = await PayingMemberAsync();
        var supporter = await PayingMemberAsync();

        var fundraiser = await FundraiserAsync(organizer, Words("picture-"));
        var words = Words("Courage ");
        await GiveAsync(supporter, fundraiser, words);

        var supporters = $"{Fundraisers}/{fundraiser}/supporters";

        await HiddenWhileWaitingAsync(supporter, new Dictionary<string, Func<Task<int>>>
        {
            ["what they wrote"] = Says(organizer.Client, supporters, words)
        });

        await AskToBeDeletedAsync(supporter);

        (await GetAsync(organizer.Client, supporters)).GetProperty("items").GetArrayLength().Should().Be(1);
    }

    private async Task<WaitingTestMember> PayingMemberAsync()
    {
        var member = await MemberAsync();
        await MayRaiseAndGiveAsync(member);

        return member;
    }

    /// <summary>One when somebody can open a picture itself, whether or not a page still shows it.</summary>
    private static Func<Task<int>> Shows(WaitingTestMember reader, string picture) => async () =>
        (await reader.Client.GetAsync($"/api/v1/media/{picture}")).StatusCode == HttpStatusCode.OK ? 1 : 0;

    /// <summary>A gift that is promised and not paid yet.</summary>
    private static async Task<HttpResponseMessage> OfferAsync(
        WaitingTestMember supporter, Guid fundraiser, string? words = null, int? everyMonths = null) =>
        await supporter.Client.PostAsJsonAsync(
            $"{Money}/donations",
            new
            {
                amount = 5m,
                currency = "GBP",
                causeCode = (await GetAsync(supporter.Client, $"{Fundraisers}/{fundraiser}"))
                    .GetProperty("causeCode").GetString(),
                message = words,
                methodKind = "Card",
                recurringIntervalMonths = everyMonths,
                idempotencyKey = Words("gift")
            },
            JsonOptions);

    private static async Task<JsonElement> MonthlyGiftAsync(WaitingTestMember supporter) =>
        (await GetAsync(supporter.Client, $"{Money}/donations/recurring/me")).EnumerateArray().Single();

    private static void ShouldHaveLeftAMonthOut(JsonElement before, JsonElement after)
    {
        after.GetProperty("chargeCount").GetInt32().Should().Be(0);
        after.GetProperty("consecutiveFailures").GetInt32().Should().Be(0, "nothing was asked of their card");
        after.GetProperty("status").GetString().Should().Be("Active");
        after.GetProperty("nextChargeAt").GetDateTimeOffset().Should().BeAfter(
            before.GetProperty("nextChargeAt").GetDateTimeOffset().AddDays(27), "it is the next month's turn");
    }

    /// <summary>One pass of the monthly gifts, as on the day this one falls due.</summary>
    private async Task ChargeWhatIsDueAsync(JsonElement gift) =>
        await Factory.Services.GetServices<IHostedService>().OfType<RecurringDonationSweep>().Single()
            .RunOnceAsync(gift.GetProperty("nextChargeAt").GetDateTimeOffset().AddSeconds(1));

    private static async Task GiveAsync(WaitingTestMember supporter, Guid fundraiser, string words)
    {
        var gift = await DataAsync(await OfferAsync(supporter, fundraiser, words));

        var payment = gift.GetProperty("payment").GetProperty("paymentIntentId").GetGuid();

        await PostAsync(supporter, $"{Money}/payment-intents/{payment}/authorize");
        await PostAsync(supporter, $"{Money}/payment-intents/{payment}/capture");
    }
}
