using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Trust.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>The name on a seller's page, and the person who reads it before the page gets its badge.</summary>
[Collection(WorkCollection.Name)]
public sealed class SellerPageNameTests : PageNameTestBase
{
    private const string Sellers = "/api/v1/marketplace/sellers";

    public SellerPageNameTests(CustomWebApplicationFactory factory) : base(factory) { }

    protected override string PageKind => "SellerProfile";

    /// <summary>Buyers are never shown the registered name.</summary>
    protected override string Shown(string name, string registeredName) => name;

    /// <summary>So there is nothing new to read when it changes.</summary>
    [Fact]
    public async Task A_new_registered_name_leaves_the_badge()
    {
        var page = await VerifiedBusinessAsync();
        var read = await ChecksOnAsync(page);

        await SucceededAsync(await RenameAsync(page, TradingName, "Quayside Holdings Ltd"));

        (await BadgeAsync(page)).Should().Be("Business");
        (await ChecksOnAsync(page)).Should().BeEquivalentTo(read);
    }

    /// <summary>What was asked for the person is over, so nobody reads a name for them any more.</summary>
    [Fact]
    public async Task A_seller_who_changes_type_leaves_no_name_to_read()
    {
        var person = await WaitForItsNameAsync();
        var name = await NewestCheckOnAsync(person.Id);

        await SucceededAsync(await RenameAsync(person with { IsBusiness = true }, TradingName));

        (await CheckAsync(name)).Status.Should().Be(VerificationStatus.Expired);
        (await StateAsync(person)).Should().Be("Unverified");
        (await BadgeAsync(person)).Should().BeNull();
    }

    /// <summary>
    /// They let go of the check on the business when they stopped selling as one. Another name with it changes nothing
    /// about that, so its papers are read again and not only the name.
    /// </summary>
    [Fact]
    public async Task A_seller_who_is_a_business_again_is_checked_again()
    {
        var business = await VerifiedBusinessAsync();
        var first = await NewestCheckOnAsync(business.Id);
        await SucceededAsync(await RenameAsync(business with { IsBusiness = false }, TradingName));
        await SucceededAsync(await RenameAsync(business, NextName, RegisteredName));
        (await BadgeAsync(business)).Should().BeNull("the starting point");

        await SucceededAsync(await AskAsync(business, await EvidenceAsync(business.Owner)));

        var second = await CheckAsync(await NewestCheckOnAsync(business.Id));
        second.Id.Value.Should().NotBe(first);
        second.Type.Should().Be(VerificationType.Business);
        second.SubjectName.Should().Be(NextName);

        await DecideAsync(second.Id.Value, Approve);

        (await BadgeAsync(business)).Should().Be("Business", "its reviewer had the new name");
    }

    protected override async Task<Guid> RegisterAsync(
        Person owner, string name, bool isBusiness, string? registeredName) =>
        (await IdentityApiClient.ReadDataAsync<Identified>(await owner.Client.PostAsJsonAsync(
            Sellers, Form(name, isBusiness, registeredName, bio: null)))).SellerId;

    protected override Task<HttpResponseMessage> RenameAsync(
        NamedPage page, string name, string? registeredName = null) =>
        page.Owner.Client.PutAsJsonAsync($"{Sellers}/me", Form(name, page.IsBusiness, registeredName, bio: null));

    protected override Task<HttpResponseMessage> DescribeAsync(NamedPage page, string name, string bio) =>
        page.Owner.Client.PutAsJsonAsync($"{Sellers}/me", Form(name, page.IsBusiness, registeredName: null, bio));

    protected override Task<HttpResponseMessage> AskAsync(NamedPage page, object sent) =>
        page.Owner.Client.PostAsJsonAsync($"{Sellers}/me/verification", sent);

    /// <summary>A seller's page has no field for it, so it is read from the row.</summary>
    protected override async Task<string> StateAsync(NamedPage page)
    {
        var id = SellerProfileId.From(page.Id);
        var seller = await Factory.ReadAsync(db =>
            db.Set<SellerProfile>().AsNoTracking().SingleAsync(row => row.Id == id));

        return seller.TrustMark.State == ListingVerificationState.None
            ? "Unverified"
            : seller.TrustMark.State.ToString();
    }

    protected override async Task<string?> BadgeAsync(NamedPage page)
    {
        var seller = await IdentityApiClient.ReadDataAsync<Seller>(
            await SignedOut().Client.GetAsync($"{Sellers}/{page.Id}"));

        return seller.IsVerified ? seller.Badge : null;
    }

    /// <summary>The whole form: whatever it leaves out is cleared.</summary>
    private static object Form(string name, bool isBusiness, string? registeredName, string? bio) => new
    {
        displayName = name,
        kind = isBusiness ? nameof(SellerKind.Business) : nameof(SellerKind.Individual),
        countryCode = "MU",
        legalName = registeredName,
        bio
    };

    // ── Wire shapes, re-declared by hand ─────────────────────────────────────────────────────

    private sealed record Identified
    {
        public Guid SellerId { get; init; }
    }

    private sealed record Seller
    {
        public bool IsVerified { get; init; }

        public string? Badge { get; init; }
    }
}
