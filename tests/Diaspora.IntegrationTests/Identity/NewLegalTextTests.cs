using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.LegalTextsWebApplicationFactory.PublishedTexts;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// What happens when an approved text is published, and then a newer one: who is asked, what they are shown, and
/// that nobody is held up while they have not answered (owner's decision 8, 23 Dec 2026).
/// </summary>
public sealed class NewLegalTextTests : IdentityTestBase<LegalTextsWebApplicationFactory>
{
    private const string Agreements = "/api/v1/privacy/agreements";

    /// <summary>Three versions whose day has come, and one whose day has not.</summary>
    private const string First = "2026-01-01";
    private const string Second = "2026-02-01";
    private const string Third = "2026-03-01";
    private const string NotYet = "2099-01-01";

    public NewLegalTextTests(LegalTextsWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_member_from_before_is_asked_about_both_texts_and_is_done_after_two_answers()
    {
        Factory.Texts.Are(Terms(First), Privacy(First));
        await SignUpAsync();

        Waiting(await AgreementsAsync()).Should().Equal($"terms {First}", $"privacy {First}");

        Waiting(await AgreeAsync("terms", First)).Should().Equal($"privacy {First}");
        Waiting(await AgreeAsync("privacy", First)).Should().BeEmpty();
        Waiting(await AgreementsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Somebody_who_agreed_while_signing_up_is_not_asked()
    {
        Factory.Texts.Are(Terms(First), Privacy(First));
        await SignUpAsync(("terms", First), ("privacy", First));

        var held = await AgreementsAsync();

        Waiting(held).Should().BeEmpty();
        held.Agreed.Should().OnlyContain(record => !record.IsDraft);
    }

    [Fact]
    public async Task A_new_version_asks_again_and_the_earlier_agreement_stays_on_record()
    {
        Factory.Texts.Are(Terms(First));
        await SignUpAsync(("terms", First));

        Factory.Texts.Are(Terms(First), Terms(Second));

        Waiting(await AgreementsAsync()).Should().Equal($"terms {Second}");

        var after = await AgreeAsync("terms", Second);

        Waiting(after).Should().BeEmpty();
        after.Agreed.Select(record => $"{record.Version} {record.Where}")
            .Should().Equal($"{Second} sign-in", $"{First} sign-up");
    }

    [Fact]
    public async Task A_corrected_spelling_asks_nobody_who_agreed_and_everybody_who_had_not()
    {
        Factory.Texts.Are(Terms(First));
        await SignUpAsync(("terms", First));
        Factory.Texts.Are(Terms(First), Terms(Second, asks: false));

        Waiting(await AgreementsAsync()).Should().BeEmpty();

        await SignUpAsync();

        Waiting(await AgreementsAsync()).Should().Equal(
            [$"terms {Second}"], "they never answered, and the corrected words are the ones that apply");
        Waiting(await AgreeAsync("terms", Second)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_draft_and_a_text_for_later_ask_nobody()
    {
        Factory.Texts.Are(Terms(First), Terms(Second, draft: true), Terms(NotYet), Privacy(First, draft: true));
        await SignUpAsync(("terms", First));

        Waiting(await AgreementsAsync()).Should().BeEmpty();
        (await CurrentAsync()).Should().Equal($"terms {First}", $"privacy {First} (draft)");
    }

    /// <summary>
    /// As it is while no lawyer has approved anything. A draft that was on the screen is on record as a draft, and
    /// the text that is approved later is asked about all the same.
    /// </summary>
    [Fact]
    public async Task Agreeing_to_a_draft_is_recorded_as_that_and_does_not_count_for_the_approved_text()
    {
        Factory.Texts.Are(Terms(First, draft: true), Privacy(First, draft: true));
        await SignUpAsync(("terms", First), ("privacy", First));

        var held = await AgreementsAsync();
        held.Agreed.Should().HaveCount(2).And.OnlyContain(record => record.IsDraft);
        Waiting(held).Should().BeEmpty();

        Factory.Texts.Are(Terms(First, draft: true), Terms(Second), Privacy(First, draft: true));

        Waiting(await AgreementsAsync()).Should().Equal($"terms {Second}");
    }

    [Theory]
    [InlineData(First)]
    [InlineData(NotYet)]
    public async Task Only_the_version_that_applies_can_be_agreed_to(string version)
    {
        Factory.Texts.Are(Terms(First), Terms(Second), Terms(NotYet));
        await SignUpAsync();

        using var refused = await PressAsync("terms", version);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await AgreementsAsync()).Agreed.Should().BeEmpty();

        (await AgreeAsync("terms", Second)).Agreed.Should().ContainSingle().Which.Version.Should().Be(Second);
    }

    /// <summary>A text is published between the moment the form was opened and the moment it was sent.</summary>
    [Fact]
    public async Task A_sign_up_that_was_being_filled_in_goes_through_and_is_asked_later()
    {
        Factory.Texts.Are(Terms(First), Terms(Second), Privacy(First));

        await SignUpAsync(("terms", First), ("privacy", First));

        var held = await AgreementsAsync();
        held.Agreed.Should().ContainSingle().Which.Document.Should().Be("privacy");
        Waiting(held).Should().Equal($"terms {Second}");
    }

    [Fact]
    public async Task An_earlier_version_stays_readable()
    {
        Factory.Texts.Are(Terms(First), Terms(Second), Terms(Third));

        (await CurrentAsync()).Should().Equal($"terms {Third}");

        var earlier = await IdentityApiClient.ReadDataAsync<LegalDocumentResponse>(
            await HttpClient.GetAsync($"/api/v1/legal/documents/terms/{First}"));

        earlier.Version.Should().Be(First);
        earlier.Introduction.Should().Be($"The Terms of Service of {First}.");
    }

    /// <summary>
    /// Asking is all that follows. A member with both texts waiting signs in, refreshes, reads, writes, downloads
    /// their data and looks at a deletion as anybody else does.
    /// </summary>
    [Fact]
    public async Task Nothing_is_refused_to_a_member_who_has_not_agreed()
    {
        Factory.Texts.Are(Terms(First), Privacy(First));
        var phone = await SignUpAsync();
        Waiting(await AgreementsAsync()).Should().HaveCount(2);

        var again = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(
            await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));
        Api.Authenticate(again.Tokens.AccessToken);

        HttpResponseMessage[] answers =
        [
            await HttpClient.GetAsync("/api/v1/auth/me"),
            await HttpClient.GetAsync("/api/v1/privacy/export"),
            await HttpClient.GetAsync("/api/v1/privacy/deletion/preview"),
            await HttpClient.GetAsync("/api/v1/notifications"),
            await HttpClient.PutAsJsonAsync("/api/v1/notifications/preferences", new { timeZoneId = "Africa/Lagos" }),
            await HttpClient.PostAsJsonAsync(
                "/api/v1/auth/refresh", new RefreshTokenRequest { RefreshToken = again.Tokens.RefreshToken })
        ];

        answers.Select(answer => answer.StatusCode).Should().OnlyContain(status => status == HttpStatusCode.OK);
        Waiting(await AgreementsAsync()).Should().HaveCount(2, "and they are still asked");
    }

    /// <summary>
    /// Two presses, or one that a bad connection sent twice: the second looks before the first is saved, and the
    /// database refuses its record.
    /// </summary>
    [Fact]
    public async Task Two_presses_at_once_are_one_record_and_both_are_told_so()
    {
        Factory.Texts.Are(Terms(First));
        await SignUpAsync();

        var first = await AgreeAsync("terms", First);

        Factory.LetTheNextPressComeLate();
        var second = await AgreeAsync("terms", First);

        first.Agreed.Should().ContainSingle();
        second.Should().BeEquivalentTo(first, "it is the same agreement, with the same date");
    }

    // ── Steps ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Signs somebody up who was shown these versions, and signs them in.</summary>
    private async Task<string> SignUpAsync(params (string Document, string Version)[] shown)
    {
        Api.ClearAuthentication();
        var phone = NextPhoneNumber();

        await IdentityApiClient.ReadDataAsync<RegistrationResponse>(await Api.RegisterAsync(
            RegistrationFor(phone) with
            {
                AgreedTo =
                [
                    .. shown.Select(text => new AgreedLegalDocument { Document = text.Document, Version = text.Version })
                ]
            }));

        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(
            await Api.VerifyPhoneAsync(new VerifyPhoneRequest
            {
                PhoneNumber = phone,
                Code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification),
                Platform = "Android",
                AppVersion = "1.0.0"
            }));

        Api.Authenticate(auth.Tokens.AccessToken);

        return phone;
    }

    private async Task<AgreementsResponse> AgreementsAsync() =>
        await IdentityApiClient.ReadDataAsync<AgreementsResponse>(await HttpClient.GetAsync(Agreements));

    private async Task<AgreementsResponse> AgreeAsync(string document, string version) =>
        await IdentityApiClient.ReadDataAsync<AgreementsResponse>(await PressAsync(document, version));

    private Task<HttpResponseMessage> PressAsync(string document, string version) =>
        HttpClient.PostAsJsonAsync(Agreements, new AgreeToLegalDocumentRequest { Document = document, Version = version });

    private async Task<IEnumerable<string>> CurrentAsync() =>
        (await IdentityApiClient.ReadDataAsync<List<LegalDocumentSummaryResponse>>(
            await HttpClient.GetAsync("/api/v1/legal/documents"))).Select(Named);

    private static IEnumerable<string> Waiting(AgreementsResponse held) => held.Waiting.Select(Named);

    private static string Named(LegalDocumentSummaryResponse text) =>
        $"{text.Document} {text.Version}{(text.IsDraft ? " (draft)" : string.Empty)}";
}
