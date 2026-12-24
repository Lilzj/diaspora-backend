using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Housing.Domain.Enums;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>The name on a landlord's page, and the person who reads it before the page gets its badge.</summary>
[Collection(HousingCollection.Name)]
public sealed class LandlordPageNameTests : PageNameTestBase
{
    private const string Landlords = "/api/v1/housing/landlords";

    public LandlordPageNameTests(CustomWebApplicationFactory factory) : base(factory) { }

    protected override string PageKind => "LandlordProfile";

    /// <summary>The page of a letting business shows the registered name beside the other one.</summary>
    protected override string Shown(string name, string registeredName) => $"{name} ({registeredName})";

    /// <summary>So a new one is as much of a change as any.</summary>
    [Fact]
    public async Task A_new_registered_name_is_read_as_well()
    {
        var page = await VerifiedBusinessAsync();

        await SucceededAsync(await RenameAsync(page, TradingName, "Quayside Holdings Ltd"));

        await ShouldWaitAsync(page);

        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);

        (await BadgeAsync(page)).Should().Be("Business");
    }

    protected override async Task<Guid> RegisterAsync(
        Person owner, string name, bool isBusiness, string? registeredName) =>
        (await IdentityApiClient.ReadDataAsync<Identified>(await owner.Client.PostAsJsonAsync(Landlords, new
        {
            displayName = name,
            legalName = registeredName,
            kind = isBusiness ? nameof(LandlordKind.EstateAgent) : nameof(LandlordKind.Individual),
            countryCode = "MU"
        }))).Id;

    protected override Task<HttpResponseMessage> RenameAsync(
        NamedPage page, string name, string? registeredName = null) =>
        page.Owner.Client.PatchAsJsonAsync($"{Landlords}/me", new { displayName = name, legalName = registeredName });

    protected override Task<HttpResponseMessage> DescribeAsync(NamedPage page, string name, string bio) =>
        page.Owner.Client.PatchAsJsonAsync($"{Landlords}/me", new { displayName = name, bio });

    protected override Task<HttpResponseMessage> AskAsync(NamedPage page, object sent) =>
        page.Owner.Client.PostAsJsonAsync($"{Landlords}/me/verification", sent);

    protected override async Task<string> StateAsync(NamedPage page) => (await ReadAsync(page.Owner, page)).State;

    protected override async Task<string?> BadgeAsync(NamedPage page)
    {
        var mark = await ReadAsync(SignedOut(), page);

        return mark.IsVerified ? mark.Badge : null;
    }

    private static async Task<Mark> ReadAsync(Person reader, NamedPage page) =>
        (await IdentityApiClient.ReadDataAsync<Landlord>(
            await reader.Client.GetAsync($"{Landlords}/{page.Id}"))).Trust;

    // ── Wire shapes, re-declared by hand ─────────────────────────────────────────────────────

    private sealed record Identified
    {
        public Guid Id { get; init; }
    }

    private sealed record Landlord
    {
        public required Mark Trust { get; init; }
    }

    private sealed record Mark
    {
        public required string State { get; init; }

        public bool IsVerified { get; init; }

        public string? Badge { get; init; }
    }
}
