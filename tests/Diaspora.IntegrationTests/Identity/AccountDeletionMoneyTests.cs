using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Money in a wallet refuses an account deletion — 21 Dec 2026. On the host that takes deposits,
/// because the money has to arrive the way a member's does: a deposit, captured by the provider's
/// signed callback.
/// </summary>
public sealed class AccountDeletionMoneyTests : IdentityTestBase<FinancialMovementWebApplicationFactory>
{
    public AccountDeletionMoneyTests(FinancialMovementWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Money_in_the_wallet_refuses_the_request_and_the_preview_lists_it()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);
        await Factory.DrainOutboxAsync();
        await ActivateFinancialIdentityAsync(auth.User.Id);
        await DepositAsync(25m);

        var refused = await HttpClient.PostAsJsonAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" });

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());

        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
        var blocker = problem.RootElement.GetProperty("blockers").EnumerateArray()
            .Should().ContainSingle(entry => entry.GetProperty("kind").GetString() == "WalletBalance").Subject;
        blocker.GetProperty("module").GetString().Should().Be("Financial");
        blocker.GetProperty("amount").GetDecimal().Should().Be(25.00m);
        blocker.GetProperty("currency").GetString().Should().Be("GBP");
        blocker.GetProperty("description").GetString().Should().Be(
            "Your GBP wallet holds 25.00 GBP. Withdraw or spend it first.");

        var preview = await HttpClient.GetAsync("/api/v1/privacy/deletion/preview");
        using var previewBody = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
        var data = previewBody.RootElement.GetProperty("data");
        data.GetProperty("canRequest").GetBoolean().Should().BeFalse();
        data.GetProperty("blockers").EnumerateArray()
            .Should().Contain(entry => entry.GetProperty("kind").GetString() == "WalletBalance");

        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK, "a refused request signs nobody out");
    }

    /// <summary>The financial identity opens pending; this host has no Trust engine to activate it.</summary>
    private async Task ActivateFinancialIdentityAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();

        var accounts = scope.ServiceProvider.GetRequiredService<IFinancialAccountRepository>();
        var identities = scope.ServiceProvider.GetRequiredService<FinancialIdentityService>();

        var account = await accounts.FindByOwnerAsync(userId, FinancialAccountType.Personal)
            ?? await identities.GetOrCreateAsync(userId, FinancialAccountType.Personal, "GBP");

        await identities.ActivateAsync(account);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>A deposit, created by the member and captured by the provider's signed callbacks.</summary>
    private async Task DepositAsync(decimal amount)
    {
        var created = await HttpClient.PostAsJsonAsync(
            new Uri("/api/v1/financial/wallets/me/deposits", UriKind.Relative),
            new { amount, currency = "GBP", methodKind = "Card", idempotencyKey = Guid.NewGuid().ToString("N") });

        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());

        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var paymentIntentId = body.RootElement.GetProperty("data").GetProperty("paymentIntentId").GetGuid();
        var minorUnits = (long)(amount * 100);

        await CallbackAsync("authorized", paymentIntentId, minorUnits);
        await CallbackAsync("captured", paymentIntentId, minorUnits);
    }

    private async Task CallbackAsync(string kind, Guid reference, long minorUnits)
    {
        var body =
            "{"
            + $"\"eventKind\":\"{kind}\","
            + $"\"externalReference\":\"{reference}\","
            + $"\"eventId\":\"{Guid.NewGuid():N}\","
            + $"\"amountMinorUnits\":{minorUnits},"
            + "\"currency\":\"GBP\"}";

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri($"/api/v1/financial/webhooks/{SimulatedPaymentGateway.ProviderName}", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        request.Headers.Add(SimulatedPaymentWebhookProcessor.SignatureHeader, SimulatedPaymentWebhookProcessor.Sign(body));

        (await HttpClient.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
