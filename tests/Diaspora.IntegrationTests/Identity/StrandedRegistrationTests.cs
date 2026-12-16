using System.Net;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// A member whose first verification text failed can still finish signing up (16 Dec 2026).
/// <para>
/// Watched in production: the SMS provider refused the first code, and registration did what
/// its handler says, keeping the account "so the member can request a code from the resend
/// endpoint". The account stayed <c>RegistrationStarted</c>. Registering again was refused
/// (the email and number are taken), signing in was refused ("cannot sign in in its current
/// state"), and a resent code could not be confirmed: <c>RegistrationStarted</c> may only move
/// to <c>PhoneVerificationPending</c>, and nothing took that step once the first text had
/// failed.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public class StrandedRegistrationTests : PooledIdentityTestBase
{
    public StrandedRegistrationTests(CustomWebApplicationFactory factory) : base(factory) { }

    private async Task<string> RegisterWhileTextsFailAsync()
    {
        var phone = NextPhoneNumber();
        Factory.OtpCodes.Refuse(phone);

        var response = await Api.RegisterAsync(RegistrationFor(phone));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().ContainEquivalentOf("Identity.Otp.DeliveryFailed");
        return phone;
    }

    [Fact]
    public async Task Signing_in_names_the_unfinished_step_once_the_password_is_proved()
    {
        var phone = await RegisterWhileTextsFailAsync();

        var right = await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword });

        right.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await right.Content.ReadAsStringAsync()).Should().ContainEquivalentOf("Identity.User.PhoneNotConfirmed");

        var wrong = await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = "Not-The-Password-1" });

        // Without the password the account's state is nobody's business.
        (await wrong.Content.ReadAsStringAsync()).Should().NotContainEquivalentOf("PhoneNotConfirmed");
    }

    [Fact]
    public async Task A_resent_code_finishes_the_registration()
    {
        var phone = await RegisterWhileTextsFailAsync();
        Factory.OtpCodes.Accept(phone);

        var resent = await Api.ResendOtpAsync(new ResendOtpRequest
        {
            PhoneNumber = phone,
            Purpose = "PhoneVerification"
        });
        resent.StatusCode.Should().Be(HttpStatusCode.OK);

        var verified = await Api.VerifyPhoneAsync(new VerifyPhoneRequest
        {
            PhoneNumber = phone,
            Code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification),
            Platform = "Android",
            AppVersion = "1.0.0"
        });
        verified.StatusCode.Should().Be(HttpStatusCode.OK);
        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(verified);
        auth.Tokens.AccessToken.Should().NotBeNullOrWhiteSpace();

        var signedIn = await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword });
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_resend_that_fails_again_leaves_the_account_where_it_was()
    {
        var phone = await RegisterWhileTextsFailAsync();

        var resent = await Api.ResendOtpAsync(new ResendOtpRequest
        {
            PhoneNumber = phone,
            Purpose = "PhoneVerification"
        });
        resent.IsSuccessStatusCode.Should().BeFalse();

        var signIn = await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword });
        (await signIn.Content.ReadAsStringAsync()).Should().ContainEquivalentOf("Identity.User.PhoneNotConfirmed");
    }
}
