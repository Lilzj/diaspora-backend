using System.Net;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// BSEC-013: a service token is refused unless a deployment turns them on.
/// <para>
/// A service token skips every live-state check, and it is signed with the member key, so whoever
/// holds that key could mint one holding the permission that moves a member's access state. The
/// platform used to accept it. Nothing legitimate presents one, because every deployment applies
/// trust decisions in process, so a deployment now refuses them, and this host runs that default
/// (<see cref="ServiceTokenRefusingWebApplicationFactory"/>). The rest of the suite turns them on to
/// reach verified members the way a Trust engine over HTTP would, and <c>ProgressiveAccessTests</c>
/// is where acceptance is asserted.
/// </para>
/// </summary>
public sealed class ServiceTokenRefusalTests : IdentityTestBase<ServiceTokenRefusingWebApplicationFactory>
{
    public ServiceTokenRefusalTests(ServiceTokenRefusingWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_service_token_signed_with_the_member_key_is_refused_and_changes_nothing()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        Api.Authenticate(auth.Tokens.AccessToken);
        await Api.SubmitVerificationAsync();

        var before = await IdentityApiClient.ReadDataAsync<AccessStateResponse>(
            await Api.GetAccessStateAsync());

        // The forgery: a token minted with the signing key, holding the one permission that moves a
        // member's access state.
        using var client = Factory.CreateClient();
        var forger = new IdentityApiClient(client);
        forger.Authenticate(TrustEngineTokenFactory.Create(auth.User.Id));

        var response = await forger.ApplyTrustDecisionAsync(new ApplyTrustDecisionRequest
        {
            UserId = auth.User.Id,
            Outcome = "UnderReview",
            DecidedBy = "whoever holds the signing key"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // The member's own token still works on this host, and their access is where it was.
        var after = await IdentityApiClient.ReadDataAsync<AccessStateResponse>(
            await Api.GetAccessStateAsync());

        after.State.Should().Be(before.State);
    }
}
