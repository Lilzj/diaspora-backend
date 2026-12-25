using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Which kinds of file an account may send, 25 Dec 2026.
/// <para>
/// The app is told what to lock from the same levels, so every account here is asked about both: what it is shown as open
/// is taken, and what it is shown as locked is refused, with what would open it.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class UploadsByKindTests : TrustOutcomeTestBase
{
    private const string Uploads = "/api/v1/media/uploads";

    private static readonly Refusal NeedsAPhoneNumber = new(
        HttpStatusCode.Forbidden,
        "media.upload.kind-not-permitted",
        "You can upload a voice note once you have confirmed your phone number.");

    private static readonly Refusal NeedsToBeVerified = NeedsAPhoneNumber with
    {
        Words = "You can upload a video once your account is verified."
    };

    private static readonly byte[] Photo = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[24]];

    /// <summary>One small file of each kind, and the lock the app shows for it where there is one.</summary>
    private static readonly Dictionary<string, Sample> Samples = new()
    {
        ["image"] = new("image/png", "market.png", Photo, MediaFeatures.PhotoUpload),
        ["verificationDocument"] = new("image/png", "passport.png", Photo),
        ["document"] = new("application/pdf", "letter.pdf", "%PDF-1.4 A letter."u8.ToArray(), MediaFeatures.DocumentUpload),
        ["archive"] = new("application/zip", "papers.zip", [0x50, 0x4B, 0x03, 0x04, .. new byte[28]]),
        ["audio"] = new("audio/mpeg", "note.mp3", [0x49, 0x44, 0x33, .. new byte[29]], MediaFeatures.AudioUpload),
        ["video"] = new("video/webm", "clip.webm", [0x1A, 0x45, 0xDF, 0xA3, .. new byte[28]], MediaFeatures.VideoUpload)
    };

    public UploadsByKindTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Photos_and_papers_come_before_the_phone_number_is_confirmed()
    {
        var person = await SignInAsync(await RegisterAsync());

        await ShouldTakeAllButAsync(person, new() { ["audio"] = NeedsAPhoneNumber, ["video"] = NeedsToBeVerified });
    }

    [Fact]
    public async Task A_confirmed_phone_number_opens_voice_notes() =>
        await ShouldTakeAllButAsync(await NewcomerAsync(), new() { ["video"] = NeedsToBeVerified });

    [Fact]
    public async Task A_check_that_waits_for_its_answer_opens_nothing_more()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        await AskToBeVerifiedAsync(SignedInAs(auth.User.Id, auth.Tokens.AccessToken));

        var person = await SignInAsync(phone);

        (await ToldAsync(person)).AccessState.Should().Be("VerificationPending");
        await ShouldTakeAllButAsync(person, new() { ["video"] = NeedsToBeVerified });
    }

    [Fact]
    public async Task A_verified_account_sends_every_kind() => await ShouldTakeAllButAsync(await MemberAsync(), []);

    [Fact]
    public async Task A_kind_that_is_reserved_is_taken_from_nobody()
    {
        var member = await MemberAsync();
        var notAccepted = new Refusal(
            HttpStatusCode.BadRequest, "media.upload.type-not-allowed", "Files of that kind are not accepted here.");

        foreach (var kind in new[] { "aiAsset", "model3D", "unknown" })
        {
            (await Refusal.ReadAsync(await SendWholeAsync(member, kind, Samples["image"]))).Should().Be(notAccepted);
            (await Refusal.ReadAsync(await StartAsync(member, kind, Samples["image"]))).Should().Be(notAccepted);
        }
    }

    /// <summary>
    /// An upload in parts may go on for a day, and somebody can lose their verification in that time. What they sent stays
    /// until the upload runs out, for whoever gets it back.
    /// </summary>
    [Fact]
    public async Task An_upload_in_parts_is_asked_about_until_it_ends()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        var member = SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
        var video = Samples["video"];

        var begun = await SessionAsync(await StartAsync(member, "video", video));
        var sent = await SessionAsync(await StartAsync(member, "video", video));
        await SucceededAsync(await SendPartAsync(member, sent, video));

        await SucceededAsync(await ApplyTrustDecisionAsync(member.Id, "Revoked", "The papers have run out."));
        member = await SignInAsync(phone);

        (await Refusal.ReadAsync(await SendPartAsync(member, begun, video))).Should().Be(NeedsToBeVerified);
        (await Refusal.ReadAsync(await CompleteAsync(member, sent))).Should().Be(NeedsToBeVerified);
        await SucceededAsync(await member.Client.DeleteAsync($"{Uploads}/{begun}"));

        await AskToBeVerifiedAsync(member);
        await SucceededAsync(await ApplyTrustDecisionAsync(member.Id, "UnderReview"));
        await SucceededAsync(await ApplyTrustDecisionAsync(member.Id, "Granted"));

        await SucceededAsync(await CompleteAsync(await SignInAsync(phone), sent));
    }

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Every kind, in one request and in parts. What is not named as refused is taken.</summary>
    private static async Task ShouldTakeAllButAsync(Person person, Dictionary<string, Refusal> refused)
    {
        var locks = (await ToldAsync(person)).Features.ToDictionary(feature => feature.Name);

        foreach (var (kind, file) in Samples)
        {
            var refusal = refused.GetValueOrDefault(kind);

            foreach (var answer in new[]
                     {
                         await SendWholeAsync(person, kind, file), await SendInPartsAsync(person, kind, file)
                     })
            {
                if (refusal is null)
                {
                    await SucceededAsync(answer);
                }
                else
                {
                    (await Refusal.ReadAsync(answer)).Should().Be(refusal);
                }
            }

            if (file.Feature is { } feature)
            {
                locks[feature].IsEnabled.Should().Be(refusal is null, $"that is what the app shows for {kind}");
            }
        }
    }

    /// <summary>What the app is told that this account may do.</summary>
    private static async Task<FeatureAccessResponse> ToldAsync(Person person) =>
        await IdentityApiClient.ReadDataAsync<FeatureAccessResponse>(
            await new IdentityApiClient(person.Client).GetFeaturesAsync());

    private static async Task AskToBeVerifiedAsync(Person person) =>
        await SucceededAsync(await new IdentityApiClient(person.Client).SubmitVerificationAsync());

    // ── Sending ──────────────────────────────────────────────────────────────────────────────

    private static async Task<HttpResponseMessage> SendWholeAsync(Person person, string kind, Sample file)
    {
        using var form = new MultipartFormDataContent();
        using var content = new ByteArrayContent(file.Bytes);

        content.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
        form.Add(content, "file", file.Name);
        form.Add(new StringContent(kind), "kind");

        return await person.Client.PostAsync($"{Uploads}/direct", form);
    }

    /// <summary>The whole way, or as far as it goes: the first answer that is not a success is the answer.</summary>
    private static async Task<HttpResponseMessage> SendInPartsAsync(Person person, string kind, Sample file)
    {
        var started = await StartAsync(person, kind, file);

        if (!started.IsSuccessStatusCode)
        {
            return started;
        }

        var session = await SessionAsync(started);
        var part = await SendPartAsync(person, session, file);

        return part.IsSuccessStatusCode ? await CompleteAsync(person, session) : part;
    }

    private static Task<HttpResponseMessage> StartAsync(Person person, string kind, Sample file) =>
        person.Client.PostAsJsonAsync(
            Uploads,
            new { kind, contentType = file.ContentType, fileName = file.Name, sizeBytes = file.Bytes.Length },
            JsonOptions);

    /// <summary>The only part there is: a file this small is not cut up.</summary>
    private static async Task<HttpResponseMessage> SendPartAsync(Person person, Guid session, Sample file)
    {
        using var content = new ByteArrayContent(file.Bytes);

        return await person.Client.PutAsync($"{Uploads}/{session}/chunks/1", content);
    }

    private static Task<HttpResponseMessage> CompleteAsync(Person person, Guid session) =>
        person.Client.PostAsync($"{Uploads}/{session}/complete", content: null);

    private static async Task<Guid> SessionAsync(HttpResponseMessage started) =>
        (await IdentityApiClient.ReadDataAsync<UploadSessionResponse>(started)).SessionId;

    private sealed record Sample(string ContentType, string Name, byte[] Bytes, string? Feature = null);
}
