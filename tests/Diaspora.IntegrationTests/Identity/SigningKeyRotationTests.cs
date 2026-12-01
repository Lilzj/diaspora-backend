using System.Net;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// BSEC-008: what replacing the JWT signing key does to a member who is signed in.
/// <para>
/// The audit asked for multi-key validation because rotating the key "signs every member out and
/// cannot be staged". It signs nobody out, and these tests are the measurement. The key signs access
/// tokens, which live fifteen minutes. It does not sign refresh tokens: a refresh token is a random
/// value stored as a SHA-256 hash (<c>RefreshTokenIssuer</c>), and redeeming one needs no access
/// token. So a host restarted on a new key refuses the old access token and renews the old session,
/// and the client answers that one 401 by renewing.
/// </para>
/// <para>
/// What a rotation does end is everything else the old key signed, and unit tests already pin each:
/// <c>A_link_signed_under_another_key_is_refused</c> in <c>EmailVerificationTests</c> and
/// <c>EmailChangeTests</c>, and the keyed hash in <c>OtpCodeGeneratorTests</c>. The procedure is
/// beside the secret in <c>fly.toml</c>, and on <c>JwtOptions.SigningKey</c>.
/// </para>
/// </summary>
public sealed class SigningKeyRotationTests : IdentityTestBase<SigningKeyWebApplicationFactory>
{
    public SigningKeyRotationTests(SigningKeyWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_host_on_a_new_key_refuses_an_access_token_signed_with_the_old_one()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        // Admitted by the host that issued it, so the refusal below is the key and nothing else.
        Api.Authenticate(auth.Tokens.AccessToken);
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK);

        using var client = Factory.Restarted.CreateClient();
        var restarted = new IdentityApiClient(client);
        restarted.Authenticate(auth.Tokens.AccessToken);

        (await restarted.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_session_opened_under_the_old_key_renews_under_the_new_one()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        Api.Authenticate(auth.Tokens.AccessToken);
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK);

        using var client = Factory.Restarted.CreateClient();
        var restarted = new IdentityApiClient(client);

        var renewal = await restarted.RefreshAsync(auth.Tokens.RefreshToken);
        var renewed = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(renewal);

        renewed.SessionId.Should().Be(
            auth.SessionId, "the member is not signed in again: the session they had goes on");

        restarted.Authenticate(renewed.Tokens.AccessToken);
        (await restarted.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK);

        // And what the session renewed to is signed with a key the old host does not hold. Without
        // this, a restarted host that ignored its new key would pass everything above.
        Api.Authenticate(renewed.Tokens.AccessToken);
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
