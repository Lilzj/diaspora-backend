using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Changing the phone number end to end — 20 Dec 2026. The mobile app asked for a code with purpose
/// <c>changePhone</c> and the server had no such purpose and no route that changed a number, so a
/// member could not change theirs at all. The phone is where step-up and recovery codes go, so every
/// rule is asserted over HTTP against the real handlers and database: the password, the code going
/// only to the new number, the number staying put until the code is entered, the notices to the
/// account's address, the taken number that must not be an oracle, codes that must not confirm, and
/// the sessions cut when it completes.
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class PhoneChangeTests : PooledIdentityTestBase
{
    private const string Change = "/api/v1/auth/phone/change";

    public PhoneChangeTests(CustomWebApplicationFactory factory) : base(factory) { }

    private CapturedPhoneChangeMail Mail => Factory.PhoneChangeMail;

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_wrong_password_changes_nothing_and_sends_nothing()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();

        var response = await RequestChange(target, "Not-The-Password-1");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Identity.User.IncorrectCurrentPassword");
        Factory.OtpCodes.HasCodeFor(target, OtpPurpose.PhoneChange).Should().BeFalse();
        Mail.To(EmailFor(phone)).Should().BeEmpty();
        (await StoredNumber(auth.User.Id)).Should().Be(phone);
    }

    [Fact]
    public async Task Without_a_session_nothing_can_be_asked_or_confirmed()
    {
        Api.ClearAuthentication();

        (await RequestChange(NextPhoneNumber(), ValidPassword)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Confirm(NextPhoneNumber(), "123456")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_code_goes_to_the_new_number_only_and_the_account_is_told_without_seeing_it()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();

        var state = await DataAsync(await RequestChange(target, ValidPassword));

        state.GetProperty("phoneNumber").GetString().Should().Be(Masked(target));
        state.GetProperty("purpose").GetString().Should().Be("PhoneChange");
        state.GetProperty("attemptsRemaining").GetInt32().Should().Be(OtpAttemptsAllowed(), "a fresh code has every attempt");

        Factory.OtpCodes.HasCodeFor(target, OtpPurpose.PhoneChange).Should().BeTrue();
        Factory.OtpCodes.HasCodeFor(phone, OtpPurpose.PhoneChange).Should().BeFalse("the code proves the new number");

        var notice = Mail.To(EmailFor(phone)).Should().ContainSingle().Subject;
        notice.Stage.Should().Be(PhoneChangeNoticeStage.Requested);
        notice.MaskedNewNumber.Should().Be(Masked(target)).And.NotBe(target);

        (await StoredNumber(auth.User.Id)).Should().Be(phone, "nothing changes until the code is entered");
    }

    [Fact]
    public async Task Asking_for_the_number_already_on_the_account_is_refused_in_plain_words()
    {
        var (phone, _) = await SignedInMemberWithConfirmedEmailAsync();
        var written = $"{phone[..4]} {phone[4..8]}-{phone[8..]}";

        var response = await RequestChange(written, ValidPassword);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should()
            .Contain("Identity.User.PhoneChangeSameNumber")
            .And.Contain("That is already the phone number on your account.");
        Factory.OtpCodes.HasCodeFor(phone, OtpPurpose.PhoneChange).Should().BeFalse();
    }

    [Fact]
    public async Task A_sixth_password_inside_fifteen_minutes_is_refused_with_a_wait()
    {
        await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            (await RequestChange(target, "Not-The-Password-1")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // The right password too: the allowance is spent before the password is read.
        var sixth = await RequestChange(target, ValidPassword);

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        sixth.Headers.RetryAfter.Should().NotBeNull();
        Factory.OtpCodes.HasCodeFor(target, OtpPurpose.PhoneChange).Should().BeFalse();
    }

    [Fact]
    public async Task A_member_with_no_confirmed_email_is_sent_the_code_and_no_notice()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        Api.Authenticate(auth.Tokens.AccessToken);
        var target = NextPhoneNumber();

        await DataAsync(await RequestChange(target, ValidPassword));

        Factory.OtpCodes.HasCodeFor(target, OtpPurpose.PhoneChange).Should().BeTrue();
        Mail.To(EmailFor(phone)).Should().BeEmpty("an address nobody proved may not be the member's");
    }

    [Fact]
    public async Task The_anonymous_resend_route_cannot_send_a_change_code()
    {
        var (phone, _) = await RegisterAndVerifyAsync();
        Api.ClearAuthentication();

        foreach (var purpose in new[] { "PhoneChange", "changePhone", "phone_change" })
        {
            var response = await Api.ResendOtpAsync(new ResendOtpRequest { PhoneNumber = phone, Purpose = purpose });

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"'{purpose}' must not reach a change code");
        }

        Factory.OtpCodes.HasCodeFor(phone, OtpPurpose.PhoneChange).Should().BeFalse();
    }

    // ── A taken number ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_number_another_account_holds_gets_the_same_answer_and_no_code()
    {
        var (taken, _) = await RegisterAndVerifyAsync();
        var (phoneA, authA) = await RegisterAndVerifyAsync();
        var (phoneB, authB) = await RegisterAndVerifyAsync();
        await ConfirmEmailOnAccount(authA.User.Id);
        await ConfirmEmailOnAccount(authB.User.Id);
        var free = NextPhoneNumber();

        Api.Authenticate(authA.Tokens.AccessToken);
        var takenResponse = await RequestChange(taken, ValidPassword);
        var takenBody = await DataAsync(takenResponse);

        Api.Authenticate(authB.Tokens.AccessToken);
        var freeResponse = await RequestChange(free, ValidPassword);
        var freeBody = await DataAsync(freeResponse);

        // The asker cannot tell the two apart: same status, same fields, the same values but the number.
        takenResponse.StatusCode.Should().Be(freeResponse.StatusCode);
        PropertyNames(takenBody).Should().BeEquivalentTo(PropertyNames(freeBody));
        takenBody.GetProperty("phoneNumber").GetString().Should().Be(Masked(taken));

        foreach (var field in new[] { "purpose", "attemptsRemaining", "resendsRemaining", "resendAvailableInSeconds" })
        {
            takenBody.GetProperty(field).ToString().Should().Be(freeBody.GetProperty(field).ToString(), field);
        }

        (takenBody.GetProperty("expiresAt").GetDateTimeOffset() - freeBody.GetProperty("expiresAt").GetDateTimeOffset())
            .Duration().Should().BeLessThan(TimeSpan.FromMinutes(1));

        // Nobody is sent a code for the taken number, and both accounts are told alike.
        Factory.OtpCodes.HasCodeFor(taken, OtpPurpose.PhoneChange).Should().BeFalse();
        Factory.OtpCodes.HasCodeFor(free, OtpPurpose.PhoneChange).Should().BeTrue();
        Mail.To(EmailFor(phoneA)).Should().ContainSingle().Which.Stage.Should().Be(PhoneChangeNoticeStage.Requested);
        Mail.To(EmailFor(phoneB)).Should().ContainSingle().Which.Stage.Should().Be(PhoneChangeNoticeStage.Requested);
        (await StoredNumber(authA.User.Id)).Should().Be(phoneA);
    }

    [Fact]
    public async Task Guessing_at_a_taken_number_reads_as_guessing_at_a_free_one()
    {
        var (taken, _) = await RegisterAndVerifyAsync();
        var (_, authA) = await RegisterAndVerifyAsync();
        var (_, authB) = await RegisterAndVerifyAsync();
        var free = NextPhoneNumber();

        Api.Authenticate(authA.Tokens.AccessToken);
        await DataAsync(await RequestChange(taken, ValidPassword));
        Api.Authenticate(authB.Tokens.AccessToken);
        await DataAsync(await RequestChange(free, ValidPassword));
        var guess = WrongCodeFor(Factory.OtpCodes.LatestFor(free, OtpPurpose.PhoneChange));

        Api.Authenticate(authA.Tokens.AccessToken);
        var atTaken = await Confirm(taken, guess);
        Api.Authenticate(authB.Tokens.AccessToken);
        var atFree = await Confirm(free, guess);

        atTaken.StatusCode.Should().Be(atFree.StatusCode).And.Be(HttpStatusCode.BadRequest);
        (await atTaken.Content.ReadAsStringAsync()).Should().Contain("Identity.Otp.IncorrectCode");
        (await atFree.Content.ReadAsStringAsync()).Should().Contain("Identity.Otp.IncorrectCode");
    }

    [Fact]
    public async Task A_number_taken_after_the_code_was_sent_is_refused_at_confirmation()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));
        var code = Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange);

        // Another account registers the number before the code is entered.
        Api.ClearAuthentication();
        await RegisterAsync(target);
        Api.Authenticate(auth.Tokens.AccessToken);

        var response = await Confirm(target, code);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Identity.User.PhoneAlreadyRegistered");
        (await StoredNumber(auth.User.Id)).Should().Be(phone);
        Mail.To(EmailFor(phone)).Should().NotContain(mail => mail.Stage == PhoneChangeNoticeStage.Completed);
    }

    // ── Entering the code ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Entering_the_code_moves_the_number_verifies_it_records_it_and_tells_the_account()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));

        var changed = await DataAsync(await Confirm(target, Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange)));

        changed.GetProperty("phoneNumber").GetString().Should().Be(Masked(target));
        changed.GetProperty("isVerified").GetBoolean().Should().BeTrue();
        changed.GetProperty("verifiedAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));

        var me = await DataAsync(await Api.GetCurrentUserAsync());
        me.GetProperty("phoneNumber").GetString().Should().Be(Masked(target));
        me.GetProperty("isPhoneVerified").GetBoolean().Should().BeTrue();
        (await StoredNumber(auth.User.Id)).Should().Be(target);

        var events = await Api.GetSecurityEventsAsync();
        (await events.Content.ReadAsStringAsync()).Should().Contain("PhoneChangeRequested").And.Contain("PhoneChanged");

        var sent = Mail.To(EmailFor(phone));
        sent.Select(mail => mail.Stage).Should().Equal(PhoneChangeNoticeStage.Requested, PhoneChangeNoticeStage.Completed);
        sent[^1].MaskedNewNumber.Should().Be(Masked(target));

        // Sign-in is by email and is unaffected; the new number is taken and the old one is free.
        (await SignIn(EmailFor(phone))).StatusCode.Should().Be(HttpStatusCode.OK);
        Api.ClearAuthentication();
        var reuse = await Api.RegisterAsync(RegistrationFor(target));
        reuse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await reuse.Content.ReadAsStringAsync()).Should().Contain("Identity.User.PhoneAlreadyRegistered");
        (await Api.RegisterAsync(RegistrationFor(phone) with { Email = $"after-{Guid.NewGuid():N}@diaspora.test" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Entering_the_code_again_after_it_worked_is_refused_in_plain_words()
    {
        await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));
        var code = Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange);
        await DataAsync(await Confirm(target, code));

        var again = await Confirm(target, code);

        again.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await again.Content.ReadAsStringAsync()).Should().Contain("That is already the phone number on your account.");
    }

    [Fact]
    public async Task Every_other_session_is_signed_out_and_the_one_that_confirmed_is_not()
    {
        var (phone, asking) = await RegisterAndVerifyAsync();
        var other = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(await SignIn(EmailFor(phone)));

        Api.Authenticate(asking.Tokens.AccessToken);
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));
        await DataAsync(await Confirm(target, Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange)));

        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK);

        Api.Authenticate(other.Tokens.AccessToken);
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Api.ClearAuthentication();
        (await Api.RefreshAsync(other.Tokens.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Changing_the_password_stops_a_change_asked_for_on_another_device()
    {
        // What the "a change was requested" notice tells the account's owner to do.
        var (phone, owner) = await RegisterAndVerifyAsync();
        var intruder = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(await SignIn(EmailFor(phone)));

        Api.Authenticate(intruder.Tokens.AccessToken);
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));
        var code = Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange);

        Api.Authenticate(owner.Tokens.AccessToken);
        (await Api.ChangePasswordAsync(new ChangePasswordRequest
        {
            CurrentPassword = ValidPassword,
            NewPassword = "Another-Horse-Battery-8"
        })).EnsureSuccessStatusCode();

        Api.Authenticate(intruder.Tokens.AccessToken);
        (await Confirm(target, code)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await StoredNumber(owner.User.Id)).Should().Be(phone);
    }

    // ── Codes that must not confirm ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_wrong_code_changes_nothing()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));

        var response = await Confirm(target, WrongCodeFor(Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Identity.Otp.IncorrectCode");
        (await StoredNumber(auth.User.Id)).Should().Be(phone);
    }

    [Fact]
    public async Task An_expired_code_changes_nothing()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));
        var code = Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange);

        await ExpireChangeCodes(auth.User.Id);

        var response = await Confirm(target, code);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Identity.Otp.Expired");
        (await StoredNumber(auth.User.Id)).Should().Be(phone);
    }

    [Fact]
    public async Task A_code_typed_with_another_number_is_refused_and_costs_nothing()
    {
        var (_, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var target = NextPhoneNumber();
        await DataAsync(await RequestChange(target, ValidPassword));
        var code = Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange);

        var elsewhere = await Confirm(NextPhoneNumber(), code);

        elsewhere.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await elsewhere.Content.ReadAsStringAsync()).Should().Contain("Identity.Otp.NotFound");

        // It was never compared, so the code still confirms the number it was sent to.
        await DataAsync(await Confirm(target, code));
        (await StoredNumber(auth.User.Id)).Should().Be(target);
    }

    [Fact]
    public async Task Another_members_code_confirms_nothing_for_either_of_them()
    {
        var (phoneA, authA) = await RegisterAndVerifyAsync();
        var (phoneB, authB) = await RegisterAndVerifyAsync();
        var target = NextPhoneNumber();

        Api.Authenticate(authA.Tokens.AccessToken);
        await DataAsync(await RequestChange(target, ValidPassword));
        var code = Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange);

        Api.Authenticate(authB.Tokens.AccessToken);
        var stolen = await Confirm(target, code);

        stolen.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StoredNumber(authB.User.Id)).Should().Be(phoneB);
        (await StoredNumber(authA.User.Id)).Should().Be(phoneA);
    }

    [Fact]
    public async Task A_step_up_code_cannot_confirm_a_change()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        (await HttpClient.PostAsJsonAsync("/api/v1/auth/step-up", new { scope = "withdrawal" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var stepUpCode = Factory.OtpCodes.LatestFor(phone, OtpPurpose.StepUpAuthentication);

        var response = await Confirm(NextPhoneNumber(), stepUpCode);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StoredNumber(auth.User.Id)).Should().Be(phone);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private static string Masked(string number) => PhoneNumber.Create(number).Masked;

    /// <summary>A six-digit code that is not <paramref name="sent"/>.</summary>
    private static string WrongCodeFor(string sent) => sent == "000000" ? "111111" : "000000";

    private Task<HttpResponseMessage> RequestChange(string number, string password) =>
        HttpClient.PostAsJsonAsync(Change, new ChangePhoneNumberRequest { PhoneNumber = number, CurrentPassword = password });

    private Task<HttpResponseMessage> Confirm(string number, string code) =>
        HttpClient.PostAsJsonAsync($"{Change}/confirm", new ConfirmPhoneNumberChangeRequest { PhoneNumber = number, Code = code });

    private Task<HttpResponseMessage> SignIn(string address) =>
        Api.LoginAsync(new LoginRequest { Email = address, Password = ValidPassword });

    /// <summary>A verified member whose email address is confirmed, signed in on the test client.</summary>
    private async Task<(string Phone, AuthenticationResponse Auth)> SignedInMemberWithConfirmedEmailAsync()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        await ConfirmEmailOnAccount(auth.User.Id);
        Api.Authenticate(auth.Tokens.AccessToken);
        return (phone, auth);
    }

    /// <summary>
    /// Confirms the address on the account in the store. The suite has no email-verification
    /// transport (its tests assert the unconfigured answer), and the notices go only to a confirmed
    /// address.
    /// </summary>
    private async Task ConfirmEmailOnAccount(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<Diaspora.Domain.Identity.Repositories.IUserRepository>();
        var user = await users.GetByIdAsync(UserId.From(userId));
        user!.ConfirmEmailVerified(user.Email!, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        users.Update(user);
        await scope.ServiceProvider.GetRequiredService<Diaspora.Domain.Abstractions.IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>Moves the member's change codes past their expiry, as ten minutes would.</summary>
    private async Task ExpireChangeCodes(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<Diaspora.Persistence.DiasporaDbContext>();
        var id = UserId.From(userId);
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);

        var expired = await context.Set<OtpChallenge>()
            .Where(challenge => challenge.UserId == id && challenge.Purpose == OtpPurpose.PhoneChange)
            .ExecuteUpdateAsync(setters => setters.SetProperty(challenge => challenge.ExpiresAt, past));

        expired.Should().Be(1);
    }

    /// <summary>The host's own allowance of wrong codes, which the suite sets below the shipped five.</summary>
    private int OtpAttemptsAllowed()
    {
        using var scope = Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IIdentityPolicyProvider>().Current.Otp.MaxVerificationAttempts;
    }

    private async Task<string> StoredNumber(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<Diaspora.Domain.Identity.Repositories.IUserRepository>();
        return (await users.GetByIdAsync(UserId.From(userId)))!.PhoneNumber.Value;
    }

    private static IEnumerable<string> PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name);

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("data").Clone();
    }
}
