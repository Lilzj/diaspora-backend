using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityProgramme;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Memberships;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a payment for a membership is for, over real HTTP (31 Dec 2026): the module that owns the membership says
/// what is due and whether it can be paid for, and it is asked when a payment is started, before a provider is
/// asked for the money, before the money is taken, and when the payment is attached.
/// </summary>
public sealed class MembershipPaymentTermsTests : MembershipPaymentBindingTestBase<CustomWebApplicationFactory>
{
    public MembershipPaymentTermsTests(CustomWebApplicationFactory factory) : base(factory)
    {
    }

    // ── Starting a payment ───────────────────────────────────────────────────────────────────

    /// <summary>The refusal says what is due, so whoever reads it knows what to do next.</summary>
    [Theory]
    [InlineData(1, "GBP")]
    [InlineData(24.99, "GBP")]
    [InlineData(26, "GBP")]
    [InlineData(25, "USD")]
    public async Task A_payment_is_started_for_what_the_membership_costs(decimal amount, string currency)
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();

        var refused = await StartPaymentAsync(membership.MembershipId, amount, currency: currency);

        await ShouldBeRefusedAsync(
            refused, HttpStatusCode.Conflict, FinancialErrorCodes.MembershipAmountMismatch, "25.00 GBP");
        (await PaymentsAsync()).Should().BeEmpty();

        (await StartPaymentAsync(membership.MembershipId, 25m)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_payment_is_not_started_for_a_membership_that_waits_for_none()
    {
        await MemberAsync();

        var membership = await ActiveMembershipAsync();

        await ShouldBeRefusedAsync(
            await StartPaymentAsync(membership.MembershipId, 25m),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipPaymentAlreadyBound);
        (await PaymentsAsync()).Should().HaveCount(1, "the one that paid for it");
    }

    /// <summary>One answer for both, so that nobody learns from it which memberships there are.</summary>
    [Fact]
    public async Task A_payment_is_started_for_a_membership_of_the_payers_own()
    {
        await MemberAsync();
        var strangers = await ApprovedMembershipAsync();

        await MemberAsync();

        var theirs = await StartPaymentAsync(strangers.MembershipId, 25m);
        var nobodys = await StartPaymentAsync(Guid.NewGuid(), 25m);

        (await SaidAsync(theirs)).Should().Be(await SaidAsync(nobodys));
        await ShouldBeRefusedAsync(theirs, HttpStatusCode.NotFound, FinancialErrorCodes.MembershipNotFound);
        (await PaymentsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_payment_is_not_started_when_there_is_nothing_to_pay()
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        await SaveProgrammeAsync(membership.OrganizationId, price: null, membership.TierId);

        await ShouldBeRefusedAsync(
            await StartPaymentAsync(membership.MembershipId, 25m),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipNotPayable);
    }

    /// <summary>A payment for something else is not asked about.</summary>
    [Fact]
    public async Task A_payment_for_something_else_is_started_as_before()
    {
        await MemberAsync();

        (await StartPaymentAsync(Guid.NewGuid(), 25m, subjectType: "MarketplaceListing"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Between the start and the money ──────────────────────────────────────────────────────

    [Fact]
    public async Task A_price_that_changes_before_the_provider_is_asked_stops_the_payment()
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        var payment = await CreateIntentAsync(membership.MembershipId, 25m);

        await SaveProgrammeAsync(membership.OrganizationId, price: 30m, membership.TierId);

        await ShouldBeRefusedAsync(
            await AuthorizePaymentAsync(payment),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipAmountMismatch,
            "30.00 GBP");
        (await PaymentAsync(payment)).Status.Should().NotBe("Authorized");

        var paid = await SettledPaymentForAsync(membership.MembershipId, 30m);

        (await BindAsync(membership.MembershipId, paid)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>The provider holds the money by then, so it is told to let go of it.</summary>
    [Fact]
    public async Task A_price_that_changes_before_the_money_is_taken_calls_the_payment_off()
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        var payment = await AuthorizedPaymentAsync(membership.MembershipId, 25m);

        await SaveProgrammeAsync(membership.OrganizationId, price: 30m, membership.TierId);

        await ShouldBeRefusedAsync(
            await CapturePaymentAsync(payment),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipAmountMismatch,
            "30.00 GBP");
        await ShouldBeCalledOffAsync(payment);
    }

    [Fact]
    public async Task A_membership_is_paid_for_once_when_two_payments_were_started()
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        var first = await AuthorizedPaymentAsync(membership.MembershipId, 25m);
        var second = await AuthorizedPaymentAsync(membership.MembershipId, 25m);

        (await CapturePaymentAsync(first)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await BindAsync(membership.MembershipId, first)).StatusCode.Should().Be(HttpStatusCode.OK);

        await ShouldBeRefusedAsync(
            await CapturePaymentAsync(second),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipPaymentAlreadyBound);
        await ShouldBeCalledOffAsync(second);
    }

    /// <summary>Refused as a request, and the payment stays as it was: the whole of it can still be taken.</summary>
    [Fact]
    public async Task A_membership_is_paid_for_in_full()
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        var payment = await AuthorizedPaymentAsync(membership.MembershipId, 25m);

        await ShouldBeRefusedAsync(
            await HttpClient.PostAsJsonAsync(
                new Uri($"{Financial}/payment-intents/{payment}/capture", UriKind.Relative), new { amount = 1m }),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipAmountMismatch,
            "25.00 GBP");
        (await PaymentAsync(payment)).Status.Should().Be("Authorized");

        (await CapturePaymentAsync(payment)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await BindAsync(membership.MembershipId, payment)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Money that has arrived ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The money is here by then, so staff are asked to return it. Once, however often the payment is sent again, and
    /// it buys nothing while they are asked.
    /// </summary>
    [Fact]
    public async Task Money_that_is_not_what_is_due_goes_before_staff_to_be_returned()
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        var payment = await SettledPaymentForAsync(membership.MembershipId, 25m);

        await SaveProgrammeAsync(membership.OrganizationId, price: 30m, membership.TierId);

        await ShouldBeRefusedAsync(
            await BindAsync(membership.MembershipId, payment),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipAmountMismatch,
            "30.00 GBP");
        await BindAsync(membership.MembershipId, payment);

        var asked = (await RefundRequestsAsync()).Should().ContainSingle().Subject;
        asked.PaymentIntentId.Should().Be(payment);
        asked.Amount.MinorUnits.Should().Be(2_500);
        asked.Status.Should().Be("Requested");
        (await MembershipAsync(membership.MembershipId)).Status.Should().Be("Approved");

        await SaveProgrammeAsync(membership.OrganizationId, price: 25m, membership.TierId);

        await ShouldBeRefusedAsync(
            await BindAsync(membership.MembershipId, payment),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipPaymentRefundAsked);
        (await MembershipAsync(membership.MembershipId)).Status.Should().Be("Approved");
        (await RefundRequestsAsync()).Should().HaveCount(1);
    }

    /// <summary>Two payments were taken before either was attached. One buys it.</summary>
    [Fact]
    public async Task A_second_payment_for_one_membership_goes_before_staff_to_be_returned()
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        var first = await SettledPaymentForAsync(membership.MembershipId, 25m);
        var second = await SettledPaymentForAsync(membership.MembershipId, 25m);

        (await BindAsync(membership.MembershipId, first)).StatusCode.Should().Be(HttpStatusCode.OK);

        await ShouldBeRefusedAsync(
            await BindAsync(membership.MembershipId, second),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipPaymentAlreadyBound);
        (await RefundRequestsAsync()).Should().ContainSingle().Which.PaymentIntentId.Should().Be(second);

        (await BindAsync(membership.MembershipId, first)).StatusCode.Should().Be(
            HttpStatusCode.OK, "the one that bought it is answered as before");
        (await RefundRequestsAsync()).Should().HaveCount(1);
    }

    // ── Renewing ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_renewal_costs_what_the_membership_costs()
    {
        await MemberAsync();

        var membership = await ActiveMembershipAsync();
        await FallDueAsync(membership.MembershipId);

        await ShouldBeRefusedAsync(
            await StartPaymentAsync(membership.MembershipId, 5m),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipAmountMismatch,
            "25.00 GBP");

        var payment = await SettledPaymentForAsync(membership.MembershipId, 25m);
        (await BindAsync(membership.MembershipId, payment)).StatusCode.Should().Be(HttpStatusCode.OK);

        var renewed = await MembershipAsync(membership.MembershipId);
        renewed.Status.Should().Be("Active");
        renewed.PaymentIntentId.Should().Be(payment);
    }

    /// <summary>A free one is renewed by asking, which <see cref="CommunityProgrammeTests"/> covers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_membership_with_a_price_is_renewed_by_paying_for_it(bool isDue)
    {
        await MemberAsync();

        var membership = await ActiveMembershipAsync();

        if (isDue)
        {
            await FallDueAsync(membership.MembershipId);
        }

        var before = await MembershipAsync(membership.MembershipId);

        await ShouldBeRefusedAsync(
            await HttpClient.PostAsJsonAsync(
                new Uri($"{Communities}/memberships/{membership.MembershipId}/renew", UriKind.Relative), new { }),
            HttpStatusCode.Conflict,
            CommunityProgrammeErrorCodes.MembershipRenewedByPaying);

        (await MembershipAsync(membership.MembershipId)).Should().Be(before);
        before.IsRenewable.Should().BeFalse("asking does not renew it");
    }

    /// <summary>
    /// The repair of an activation that never landed looks at memberships that wait for a payment, and one that has
    /// fallen due waits for the next one.
    /// </summary>
    [Fact]
    public async Task A_payment_buys_one_period()
    {
        var member = await MemberAsync();

        var membership = await ActiveMembershipAsync();
        await FallDueAsync(membership.MembershipId);

        (await RunReconciliationAsync()).Should().Be(0);

        await AnnounceAgainAsync(membership.PaymentIntentId!.Value);
        (await MembershipAsync(membership.MembershipId)).Status.Should().Be("RenewalDue");

        // The next payment, whose activation never landed, is still repaired.
        var payment = await SettledPaymentForAsync(membership.MembershipId, 25m);
        await BindWithoutActivatingAsync(member.AccessToken, membership.MembershipId, payment);

        (await RunReconciliationAsync()).Should().Be(1);
        await Factory.DrainOutboxAsync();

        var renewed = await MembershipAsync(membership.MembershipId);
        renewed.Status.Should().Be("Active");
        renewed.PaymentIntentId.Should().Be(payment);
    }

    // ── The organization behind it ───────────────────────────────────────────────────────────

    /// <summary>
    /// An organization that closes with its owner's account takes no money while it waits, and takes it again when
    /// they come back.
    /// </summary>
    [Fact]
    public async Task An_organization_that_closes_with_an_account_takes_no_payment_for_a_membership()
    {
        var owner = await MemberAsync();
        var organizationId = await CreateOrganizationAsync();
        await PublishAsync(organizationId);
        var programme = await SaveProgrammeAsync(organizationId);

        var member = await MemberAsync();
        var membership = await ApplyAsync(organizationId, programme);

        SignedInAs(owner);
        await ApproveAsync(membership.MembershipId);

        SignedInAs(member);
        var held = await AuthorizedPaymentAsync(membership.MembershipId, 25m);

        SignedInAs(owner);
        (await HttpClient.PostAsJsonAsync(
                new Uri("/api/v1/privacy/deletion", UriKind.Relative),
                new { currentPassword = ValidPassword, confirmation = "DELETE" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        SignedInAs(member);
        await ShouldBeRefusedAsync(
            await StartPaymentAsync(membership.MembershipId, 25m),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.MembershipNotPayable);
        await ShouldBeRefusedAsync(
            await CapturePaymentAsync(held), HttpStatusCode.Conflict, FinancialErrorCodes.MembershipNotPayable);
        await ShouldBeCalledOffAsync(held);

        await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(await Api.LoginAsync(
            new LoginRequest { Email = EmailFor(owner.Phone), Password = ValidPassword }));

        SignedInAs(member);
        (await StartPaymentAsync(membership.MembershipId, 25m)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>The answer does not say why, because the member does not run it.</summary>
    [Theory]
    [InlineData("Suspended")]
    [InlineData("Archived")]
    public async Task An_organization_that_is_out_of_action_takes_no_payment_for_a_membership(string status)
    {
        await MemberAsync();

        var membership = await ApprovedMembershipAsync();
        await PublishAsync(membership.OrganizationId);

        await ChangeAsync(async db =>
        {
            var organization = await OrganizationAsync(db, membership.OrganizationId);

            if (status == "Suspended")
            {
                organization.Suspend("Asks for fees.", moderatorId: null, DateTimeOffset.UtcNow);
            }
            else
            {
                organization.Archive(DateTimeOffset.UtcNow, changedBy: null, reason: null)
                    .IsSuccess.Should().BeTrue();
            }

            organization.Status.ToString().Should().Be(status);
        });

        var refused = await StartPaymentAsync(membership.MembershipId, 25m);
        var (_, words) = await SaidAsync(refused);

        await ShouldBeRefusedAsync(refused, HttpStatusCode.Conflict, FinancialErrorCodes.MembershipNotPayable);
        words.Should().NotContainEquivalentOf(status);

        await ChangeAsync(async db =>
        {
            var organization = await OrganizationAsync(db, membership.OrganizationId);

            if (status == "Suspended")
            {
                organization.Clear(moderatorId: null, DateTimeOffset.UtcNow);
            }
            else
            {
                organization.RestoreFromArchive(DateTimeOffset.UtcNow, changedBy: null).IsSuccess.Should().BeTrue();
            }
        });

        (await StartPaymentAsync(membership.MembershipId, 25m)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A membership that was paid for and is active.</summary>
    private async Task<MembershipShape> ActiveMembershipAsync()
    {
        var membership = await ApprovedMembershipAsync();
        var payment = await SettledPaymentForAsync(membership.MembershipId, 25m);

        (await BindAsync(membership.MembershipId, payment)).StatusCode.Should().Be(HttpStatusCode.OK);

        var active = await MembershipAsync(membership.MembershipId);
        active.Status.Should().Be("Active");

        return active;
    }

    private async Task PublishAsync(Guid organizationId)
    {
        var published = await HttpClient.PostAsJsonAsync(
            new Uri($"{CommunityLife}/organizations/{organizationId}/publish", UriKind.Relative), new { });

        published.StatusCode.Should().Be(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
    }

    private async Task<Guid> AuthorizedPaymentAsync(Guid membershipId, decimal amount)
    {
        var payment = await CreateIntentAsync(membershipId, amount);

        (await AuthorizePaymentAsync(payment)).StatusCode.Should().Be(HttpStatusCode.OK);

        return payment;
    }

    /// <summary>What the module's own sweep does on the day.</summary>
    private Task FallDueAsync(Guid membershipId) =>
        ChangeAsync(async db =>
        {
            var id = ProgrammeMembershipId.From(membershipId);
            var membership = await db.Set<ProgrammeMembership>().SingleAsync(row => row.Id == id);

            membership.MoveTo(
                    ProgrammeMembershipStatus.RenewalDue, Guid.NewGuid(), DateTimeOffset.UtcNow, MembershipActor.System)
                .IsSuccess.Should().BeTrue();
        });

    /// <summary>The fact that a payment settled, delivered to the module that owns the membership once more.</summary>
    private async Task AnnounceAgainAsync(Guid paymentIntentId)
    {
        await ChangeAsync(async db =>
        {
            var id = PaymentIntentId.From(paymentIntentId);

            (await db.Set<Diaspora.Modules.Financial.Domain.Memberships.MembershipPaymentBinding>()
                    .SingleAsync(row => row.PaymentIntentId == id))
                .Reannounce(DateTimeOffset.UtcNow);
        });

        await Factory.DrainOutboxAsync();
    }

    private static async Task<Organization> OrganizationAsync(DiasporaDbContext db, Guid organizationId)
    {
        var id = OrganizationId.From(organizationId);

        return await db.Set<Organization>().SingleAsync(row => row.Id == id);
    }

    private async Task ChangeAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task<PaymentShape> PaymentAsync(Guid paymentIntentId) =>
        await ReadDataAsync<PaymentShape>(await HttpClient.GetAsync(
            new Uri($"{Financial}/payment-intents/{paymentIntentId}", UriKind.Relative)));

    private async Task<List<PaymentShape>> PaymentsAsync() =>
        await ReadDataAsync<List<PaymentShape>>(await HttpClient.GetAsync(
            new Uri($"{Financial}/payment-intents", UriKind.Relative)));

    private async Task<List<RefundRequestShape>> RefundRequestsAsync() =>
        await ReadDataAsync<List<RefundRequestShape>>(await HttpClient.GetAsync(
            new Uri($"{Financial}/refund-requests/me", UriKind.Relative)));

    private async Task ShouldBeCalledOffAsync(Guid paymentIntentId)
    {
        var payment = await PaymentAsync(paymentIntentId);

        payment.Status.Should().Be("Cancelled");
        payment.Captured.MinorUnits.Should().Be(0);
    }

    private static async Task ShouldBeRefusedAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string? names = null)
    {
        var (said, words) = await SaidAsync(response);

        response.StatusCode.Should().Be(status, words);
        said.Should().Be(code, words);

        if (names is not null)
        {
            words.Should().Contain(names);
        }
    }

    private static async Task<(string? Code, string? Words)> SaidAsync(HttpResponseMessage response)
    {
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        return (
            problem.TryGetProperty("code", out var code) ? code.GetString() : null,
            problem.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }

    private sealed record RefundRequestShape(Guid PaymentIntentId, string Status, MoneyShape Amount);
}
