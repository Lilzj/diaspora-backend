using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// People gave to a fundraiser, so the erasure keeps it in public and takes the member who ran it off it: their
/// name and their pictures. It reads that way from the moment they ask for their account to be deleted, because
/// they are told it is hidden straight away (23 Dec 2026).
/// </summary>
[Collection(FinanceCollection.Name)]
public sealed class FinancialHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Fundraisers = "/api/v1/communities/campaigns";
    private const string Money = "/api/v1/financial";

    public FinancialHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_fundraiser_stays_without_the_name_and_the_pictures_of_whoever_runs_it()
    {
        var organizer = await PayingMemberAsync();
        var reader = await PayingMemberAsync();

        var picture = Words("picture-");
        var fundraiser = await FundraiserAsync(organizer, picture);
        await PostAsync(organizer, $"{Fundraisers}/{fundraiser}/updates", new
        {
            title = "The first week",
            body = "Thank you all.",
            mediaReferences = new[] { picture }
        });

        var page = $"{Fundraisers}/{fundraiser}";
        var name = (await GetAsync(reader.Client, page)).GetProperty("organizerName").GetString()!;

        async Task<JsonElement> InTheListAsync() =>
            (await GetAsync(reader.Client, $"{Fundraisers}?countryCode={Country}&take=50"))
            .GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("campaignId").GetGuid() == fundraiser);
        async Task<JsonElement> TheCauseAsync()
        {
            var code = (await GetAsync(reader.Client, page)).GetProperty("causeCode").GetString();

            return (await GetAsync(reader.Client, $"{Money}/donations/causes?countryCode={Country}"))
                .EnumerateArray().Single(cause => cause.GetProperty("code").GetString() == code);
        }

        static int Has(JsonElement part, string words) =>
            part.GetRawText().Contains(words, StringComparison.Ordinal) ? 1 : 0;

        await HiddenWhileWaitingAsync(organizer, new Dictionary<string, Func<Task<int>>>
        {
            ["the name on its page"] = Says(reader.Client, page, name),
            ["the picture on its page"] = Says(reader.Client, page, picture),
            ["the name in the list"] = async () => Has(await InTheListAsync(), name),
            ["the picture in the list"] = async () => Has(await InTheListAsync(), picture),
            ["the name on what one gives to"] = async () => Has(await TheCauseAsync(), name),
            ["the picture on what one gives to"] = async () => Has(await TheCauseAsync(), picture),
            ["the name on what they told the supporters"] = Says(reader.Client, $"{page}/updates", name),
            ["the picture on what they told the supporters"] = Says(reader.Client, $"{page}/updates", picture)
        });

        await AskToBeDeletedAsync(organizer);

        (await Says(reader.Client, page, "The whole story, at length.")()).Should().Be(1, "people gave to it");
        (await Says(reader.Client, $"{page}/updates", "Thank you all.")()).Should().Be(1);
        (await Says((await StaffAsync()).Client, page, name)()).Should().Be(1, "a report can still be looked into");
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

    private static async Task GiveAsync(WaitingTestMember supporter, Guid fundraiser, string words)
    {
        var gift = await PostAsync(supporter, $"{Money}/donations", new
        {
            amount = 5m,
            currency = "GBP",
            causeCode = (await GetAsync(supporter.Client, $"{Fundraisers}/{fundraiser}"))
                .GetProperty("causeCode").GetString(),
            message = words,
            methodKind = "Card",
            idempotencyKey = Words("gift")
        });

        var payment = gift.GetProperty("payment").GetProperty("paymentIntentId").GetGuid();

        await PostAsync(supporter, $"{Money}/payment-intents/{payment}/authorize");
        await PostAsync(supporter, $"{Money}/payment-intents/{payment}/capture");
    }
}
