using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Agreements;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Which Terms and which Privacy Policy a member agreed to, over HTTP (23 Dec 2026).
/// <para>
/// Every body here is written as JSON and not through the contract, because two of the callers this has to
/// serve are an app that knows nothing of it and one that sends a version from last week.
/// </para>
/// <para>
/// The texts are the ones that ship, and nothing here depends on what they are called, how long they are or whether
/// they are drafts: publishing an approved text is a new file, and must not need a change to these. What a draft
/// means is in <see cref="NewLegalTextTests"/>.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class MemberAgreementTests : PooledIdentityTestBase
{
    private const string Documents = "/api/v1/legal/documents";
    private const string Agreements = "/api/v1/privacy/agreements";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public MemberAgreementTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── The texts, for anybody ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_current_texts_are_listed_for_somebody_with_no_account()
    {
        using var anonymous = Factory.CreateClient();
        using var response = await anonymous.GetAsync(Documents);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var documents = (await DataAsync(response)).EnumerateArray().ToList();

        documents.Select(document => Text(document, "document")).Should().Equal("terms", "privacy");

        documents.Should().OnlyContain(document =>
            Text(document, "title").Length > 0 && Has(document, "isDraft") && Has(document, "appliesFrom"));
        documents.Should().NotContain(document => Has(document, "sections"),
            "the list says which versions are current; the words are asked for one at a time");

        response.Headers.CacheControl!.Public.Should().BeTrue("anybody gets the same answer");
        response.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromMinutes(5), "a new version has to be seen soon");
    }

    [Fact]
    public async Task A_text_is_read_by_its_version()
    {
        using var anonymous = Factory.CreateClient();

        foreach (var shown in await CurrentAsync())
        {
            using var response = await anonymous.GetAsync($"{Documents}/{shown.Document}/{shown.Version}");

            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

            var text = await DataAsync(response);

            Text(text, "document").Should().Be(shown.Document);
            Text(text, "title").Should().Be(shown.Title);
            Text(text, "version").Should().Be(shown.Version, "the words and the version they are recorded under arrive together");
            text.GetProperty("isDraft").GetBoolean().Should().Be(shown.IsDraft);
            Text(text, "introduction").Should().NotBeNullOrWhiteSpace();
            text.GetProperty("sections").EnumerateArray().Should().NotBeEmpty().And.OnlyContain(section =>
                section.GetProperty("heading").GetString()!.Length > 0 && section.GetProperty("paragraphs").GetArrayLength() > 0);

            response.Headers.CacheControl!.Public.Should().BeTrue("anybody gets the same answer");
            response.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromDays(365),
                "a text never changes under its version, so a phone needs to ask for it once");
        }
    }

    [Theory]
    [InlineData("terms", "2020-01-01")]
    [InlineData("cookies", "2026-10-07")]
    public async Task A_text_that_is_not_there_is_not_found_and_not_remembered(string document, string version)
    {
        using var anonymous = Factory.CreateClient();
        using var response = await anonymous.GetAsync($"{Documents}/{document}/{version}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var problem = await BodyAsync(response);
        Text(problem, "code").Should().Be("Identity.Legal.TextNotFound");
        Text(problem, "detail").Should().Be("We could not find that text.");
        response.Headers.CacheControl.Should().BeNull("a version that is missing today may be published tomorrow");
    }

    // ── Signing up ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_sign_up_records_the_versions_that_were_shown()
    {
        var shown = await CurrentAsync();
        var phone = await SignUpAsync(shown);

        await SignInForTheFirstTimeAsync(phone);
        var held = await AgreementsAsync();

        Agreed(held).Should().Equal(shown.Select(text => (text.Document, text.Version, "sign-up")));
        held.GetProperty("agreed").EnumerateArray().Should().OnlyContain(record =>
            record.GetProperty("agreedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5)
            && record.GetProperty("agreedAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow.AddMinutes(1));
        held.GetProperty("agreed").EnumerateArray().Select(record => record.GetProperty("isDraft").GetBoolean())
            .Should().Equal(shown.Select(text => text.IsDraft), "a draft that was agreed to says that it was one");
    }

    [Fact]
    public async Task An_app_from_before_signs_up_and_nothing_is_recorded()
    {
        var phone = await SignUpAsync();

        await SignInForTheFirstTimeAsync(phone);

        Agreed(await AgreementsAsync()).Should().BeEmpty("the app showed no version, so there is none to record");
    }

    /// <summary>
    /// Whatever arrives that is not a current version: last week's, one nobody published, a document there is not,
    /// the same one twice, and an entry that says nothing. None of it stands in the way of the account.
    /// </summary>
    [Fact]
    public async Task A_version_that_is_not_the_current_one_is_left_out_and_the_sign_up_goes_through()
    {
        var terms = (await CurrentAsync()).Single(text => text.Document == "terms");

        var phone = await SignUpAsync(new object?[]
        {
            new { document = "privacy", version = "2020-01-01" },
            new { document = "cookies", version = terms.Version },
            new { document = "terms", version = terms.Version },
            new { document = "terms", version = terms.Version },
            new { document = "terms" },
            null
        });

        await SignInForTheFirstTimeAsync(phone);

        Agreed(await AgreementsAsync()).Should().Equal((terms.Document, terms.Version, "sign-up"));
    }

    /// <summary>
    /// The account is made and then the text message fails, so the answer is a 503 about an account that exists.
    /// The member finishes with a code sent again, and what they agreed to has to be there.
    /// </summary>
    [Fact]
    public async Task What_was_agreed_to_is_kept_when_the_first_text_message_fails()
    {
        var shown = await CurrentAsync();
        var phone = NextPhoneNumber();
        Factory.OtpCodes.Refuse(phone);

        await SignUpAsync(shown, phone: phone, expected: HttpStatusCode.ServiceUnavailable);

        Factory.OtpCodes.Accept(phone);
        (await Api.ResendOtpAsync(new ResendOtpRequest { PhoneNumber = phone, Purpose = "PhoneVerification" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await SignInForTheFirstTimeAsync(phone);

        Agreed(await AgreementsAsync()).Should().Equal(shown.Select(text => (text.Document, text.Version, "sign-up")));
    }

    // ── Agreeing later ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_member_from_before_agrees_and_the_answer_says_so()
    {
        await SignInForTheFirstTimeAsync(await SignUpAsync());
        var terms = (await CurrentAsync()).Single(text => text.Document == "terms");

        using var response = await AgreeAsync(terms.Document, terms.Version);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Agreed(await DataAsync(response)).Should().Equal((terms.Document, terms.Version, "sign-in"));
        Agreed(await AgreementsAsync()).Should().Equal((terms.Document, terms.Version, "sign-in"));
    }

    [Fact]
    public async Task Agreeing_twice_is_one_record_with_the_first_date()
    {
        await SignInForTheFirstTimeAsync(await SignUpAsync());
        var terms = (await CurrentAsync()).Single(text => text.Document == "terms");

        using var first = await AgreeAsync(terms.Document, terms.Version);
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var once = await AgreementsAsync();

        using var second = await AgreeAsync(terms.Document, terms.Version);
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());

        (await AgreementsAsync()).GetRawText().Should().Be(once.GetRawText(), "the second changed nothing, the date included");
    }

    [Theory]
    [InlineData("terms", "2020-01-01", HttpStatusCode.Conflict, "Identity.Agreements.TextHasChanged",
        "This text has changed since you opened it. Please read the new version first.")]
    [InlineData("cookies", "2026-10-07", HttpStatusCode.NotFound, "Identity.Legal.TextNotFound",
        "We could not find that text.")]
    public async Task Agreeing_to_a_version_that_is_not_the_current_one_is_refused_with_a_sentence(
        string document, string version, HttpStatusCode status, string code, string sentence)
    {
        await SignInForTheFirstTimeAsync(await SignUpAsync());

        using var response = await AgreeAsync(document, version);

        response.StatusCode.Should().Be(status);
        var problem = await BodyAsync(response);
        Text(problem, "code").Should().Be(code);
        Text(problem, "detail").Should().Be(sentence);

        Agreed(await AgreementsAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "document": "terms" }""")]
    [InlineData("""{ "document": "terms", "version": null }""")]
    public async Task An_answer_that_does_not_say_which_text_was_read_is_refused(string body)
    {
        await SignInForTheFirstTimeAsync(await SignUpAsync());

        using var answer = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await HttpClient.PostAsync(Agreements, answer);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        Agreed(await AgreementsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task What_somebody_agreed_to_is_theirs_and_needs_them_signed_in()
    {
        using var anonymous = Factory.CreateClient();

        (await anonymous.GetAsync(Agreements)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync(Agreements, new { document = "terms", version = "2026-10-07" }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var shown = await CurrentAsync();
        await SignInForTheFirstTimeAsync(await SignUpAsync(shown));
        Agreed(await AgreementsAsync()).Should().HaveCount(2);

        await SignInForTheFirstTimeAsync(await SignUpAsync());
        Agreed(await AgreementsAsync()).Should().BeEmpty("another member's agreements are not this one's");
    }

    // ── The download ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_download_says_what_was_agreed_to_and_when()
    {
        var shown = await CurrentAsync();
        await SignInForTheFirstTimeAsync(await SignUpAsync(shown));

        using var response = await HttpClient.GetAsync("/api/v1/privacy/export");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var section = (await DataAsync(response)).GetProperty("sections").EnumerateArray().Should()
            .ContainSingle(entry => Text(entry, "dataSet") == "what you agreed to").Subject;

        Text(section, "module").Should().Be("Identity");

        var records = section.GetProperty("records").EnumerateArray().ToList();

        records.Select(record => (Text(record, "document"), Text(record, "version"), Text(record, "where")))
            .Should().Equal(shown.Select(text => (text.Title, text.Version, "sign-up")), "a text is named as the app names it");
        records.Select(record => record.GetProperty("isDraft").GetBoolean())
            .Should().Equal(shown.Select(text => text.IsDraft));
        records.Should().OnlyContain(record =>
            record.GetProperty("agreedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));
        records[0].EnumerateObject().Select(field => field.Name).Should().Equal(
            ["document", "version", "isDraft", "agreedAt", "where"], "no internet address and no device is kept with it");
    }

    // ── A deletion ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_deletion_keeps_what_was_agreed_to_and_says_so_before_and_after()
    {
        var member = await SignInForTheFirstTimeAsync(await SignUpAsync(await CurrentAsync()));

        var preview = await Factory.PreviewModuleAsync("Identity", member);

        await Factory.EraseAccountAsync(member);
        var receipt = await Factory.EraseModuleAsync("Identity", member);

        foreach (var said in new[] { preview, receipt })
        {
            var line = said.Should().ContainSingle(entry => entry.DataSet == "what you agreed to").Subject;

            line.Outcome.Should().Be(ErasureOutcome.Retained);
            line.RecordsAffected.Should().Be(2);
            line.Reason.Should().Be("Kept for 12 months for complaints and legal claims, then deleted.");
        }

        (await Factory.ReadAsync(db => db.Set<MemberAgreement>().AsNoTracking()
            .CountAsync(record => record.UserId == UserId.From(member)))).Should().Be(2, "kept is kept");
    }

    [Fact]
    public async Task Somebody_who_agreed_to_nothing_is_told_nothing_about_it()
    {
        var member = await SignInForTheFirstTimeAsync(await SignUpAsync());

        (await Factory.PreviewModuleAsync("Identity", member)).Should().NotBeEmpty()
            .And.NotContain(line => line.DataSet == "what you agreed to");

        await Factory.EraseAccountAsync(member);

        (await Factory.EraseModuleAsync("Identity", member)).Should().NotBeEmpty()
            .And.NotContain(line => line.DataSet == "what you agreed to");
    }

    // ── Steps ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Signs somebody up with exactly the fields an app sent before this existed, and then what a newer one adds.
    /// </summary>
    private async Task<string> SignUpAsync(
        object? agreedTo = null, string? phone = null, HttpStatusCode expected = HttpStatusCode.Created)
    {
        phone ??= NextPhoneNumber();

        var body = JsonSerializer.SerializeToNode(RegistrationFor(phone), Json)!.AsObject();
        body.Remove("agreedTo");
        body.Remove("allowsMarketing");

        if (agreedTo is not null)
        {
            body["agreedTo"] = JsonSerializer.SerializeToNode(agreedTo, Json);
        }

        using var response = await HttpClient.PostAsJsonAsync<JsonObject>("/api/v1/auth/register", body);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());

        return phone;
    }

    private async Task<Guid> SignInForTheFirstTimeAsync(string phone)
    {
        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(
            await Api.VerifyPhoneAsync(new VerifyPhoneRequest
            {
                PhoneNumber = phone,
                Code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification),
                Platform = "Android",
                AppVersion = "1.0.0"
            }));

        Api.Authenticate(auth.Tokens.AccessToken);

        return auth.User.Id;
    }

    private Task<HttpResponseMessage> AgreeAsync(string document, string version) =>
        HttpClient.PostAsJsonAsync(Agreements, new { document, version });

    private async Task<JsonElement> AgreementsAsync()
    {
        using var response = await HttpClient.GetAsync(Agreements);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        return await DataAsync(response);
    }

    /// <summary>The versions an app would show and send: the ones the platform says are current.</summary>
    private async Task<List<ShownText>> CurrentAsync()
    {
        using var anonymous = Factory.CreateClient();
        using var response = await anonymous.GetAsync(Documents);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        return
        [
            .. (await DataAsync(response)).EnumerateArray()
                .Select(document => new ShownText(
                    Text(document, "document"),
                    Text(document, "version"),
                    Text(document, "title"),
                    document.GetProperty("isDraft").GetBoolean()))
        ];
    }

    private static List<(string Document, string Version, string Where)> Agreed(JsonElement held) =>
    [
        .. held.GetProperty("agreed").EnumerateArray()
            .Select(record => (Text(record, "document"), Text(record, "version"), Text(record, "where")))
    ];

    private static string Text(JsonElement element, string property) => element.GetProperty(property).GetString()!;

    private static bool Has(JsonElement element, string property) => element.TryGetProperty(property, out _);

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response) =>
        (await BodyAsync(response)).GetProperty("data");

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>What the list says about a text. An app sends back only which one it is.</summary>
    private sealed record ShownText(
        string Document,
        string Version,
        [property: JsonIgnore] string Title,
        [property: JsonIgnore] bool IsDraft);
}
