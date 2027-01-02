using System.Net;
using System.Net.Http.Json;
using Diaspora.Application.Abstractions;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>A code confirms what it was asked for, and nothing else.</summary>
[Collection(IdentityCollection.Name)]
public sealed class CodesForMoneyTests : PooledIdentityTestBase
{
    private static readonly Uri Ask = new("/api/v1/auth/step-up", UriKind.Relative);
    private static readonly Uri Confirm = new("/api/v1/auth/step-up/verify", UriKind.Relative);

    public CodesForMoneyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(StepUpScopes.PayoutDestination, OtpPurpose.PayoutDestination, StepUpScopes.Withdrawal)]
    [InlineData(StepUpScopes.Withdrawal, OtpPurpose.Withdrawal, StepUpScopes.PayoutDestination)]
    public async Task A_code_confirms_what_it_was_asked_for(string asked, OtpPurpose purpose, string other)
    {
        var phone = await SignedInAsync();
        (await HttpClient.PostAsJsonAsync(Ask, new { scope = asked })).StatusCode.Should().Be(HttpStatusCode.OK);
        var code = Factory.OtpCodes.LatestFor(phone, purpose);

        (await HttpClient.PostAsJsonAsync(Confirm, new { scope = other, code })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        (await HttpClient.PostAsJsonAsync(Confirm, new { scope = asked, code })).StatusCode
            .Should().Be(HttpStatusCode.OK, "trying it elsewhere costs it nothing");
    }

    [Fact]
    public async Task Asking_for_one_leaves_the_other_as_it_was()
    {
        var phone = await SignedInAsync();
        await HttpClient.PostAsJsonAsync(Ask, new { scope = StepUpScopes.PayoutDestination });
        var first = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PayoutDestination);
        await HttpClient.PostAsJsonAsync(Ask, new { scope = StepUpScopes.Withdrawal });

        (await HttpClient.PostAsJsonAsync(Confirm, new { scope = StepUpScopes.PayoutDestination, code = first }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<string> SignedInAsync()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        return phone;
    }
}
