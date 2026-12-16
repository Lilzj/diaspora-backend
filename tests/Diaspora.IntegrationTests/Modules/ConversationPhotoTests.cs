using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A photograph sent in a conversation (16 Dec 2026).
/// <para>
/// A message could carry an attachment, and Media held the bytes, but nothing told Media who a
/// message's attachment was for. A chat photograph is private to whoever uploaded it, so the
/// person it was sent to could not open it, and nothing claimed it for the message, so Media's
/// sweeper would have deleted it a day later. The app refused photographs outright as a result.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class ConversationPhotoTests : PooledIdentityTestBase
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public ConversationPhotoTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task The_person_a_photo_is_sent_to_can_open_it()
    {
        var (sender, recipient) = (await MemberAsync(), await MemberAsync());

        Api.Authenticate(sender.Token);
        var conversationId = await OpenConversationAsync(recipient.UserId, "photo-recipient");
        var mediaId = await UploadAsync();
        await SendPhotoAsync(conversationId, mediaId, "p-1");

        Api.Authenticate(recipient.Token);
        var signed = await HttpClient.PostAsJsonAsync(
            $"/api/v1/media/{mediaId}/signed-url", new { variant = "original" });

        signed.StatusCode.Should().Be(
            HttpStatusCode.OK,
            "the person a photo was sent to may open it, and before this they got a 404: "
            + await signed.Content.ReadAsStringAsync());

        var url = await DataAsync(signed, data => data.GetProperty("url").GetString()!);

        // No token on this client, exactly as an image loader on a device has none.
        using var imageLoader = Factory.CreateClient();
        var fetched = await imageLoader.GetAsync(PathAndQueryOf(url));

        fetched.StatusCode.Should().Be(HttpStatusCode.OK);
        (await fetched.Content.ReadAsByteArrayAsync()).Should().Equal(OnePixelPng);
    }

    [Fact]
    public async Task Somebody_outside_the_conversation_cannot_open_it()
    {
        var (sender, recipient, outsider) = (await MemberAsync(), await MemberAsync(), await MemberAsync());

        Api.Authenticate(sender.Token);
        var conversationId = await OpenConversationAsync(recipient.UserId, "photo-outsider");
        var mediaId = await UploadAsync();
        await SendPhotoAsync(conversationId, mediaId, "p-2");

        Api.Authenticate(outsider.Token);

        (await HttpClient.PostAsJsonAsync($"/api/v1/media/{mediaId}/signed-url", new { variant = "original" }))
            .StatusCode.Should().Be(
                HttpStatusCode.NotFound,
                "the photo is private to the conversation, and a refusal must not say it exists");

        (await HttpClient.GetAsync($"/api/v1/media/{mediaId}/content"))
            .IsSuccessStatusCode.Should().BeFalse("the bytes are not served to an outsider either");
    }

    [Fact]
    public async Task A_sent_photo_is_claimed_by_its_message_so_the_sweeper_keeps_it()
    {
        var (sender, recipient) = (await MemberAsync(), await MemberAsync());

        Api.Authenticate(sender.Token);
        var conversationId = await OpenConversationAsync(recipient.UserId, "photo-claimed");
        var mediaId = await UploadAsync();
        var messageId = await SendPhotoAsync(conversationId, mediaId, "p-3");

        var reference = await DataAsync(
            await HttpClient.GetAsync($"/api/v1/media/{mediaId}"),
            data => data.GetProperty("reference").Clone());

        reference.ValueKind.Should().Be(JsonValueKind.Object, "an unclaimed upload is swept after a day");
        reference.GetProperty("ownerType").GetString().Should().BeEquivalentTo("Message");
        reference.GetProperty("ownerId").GetGuid().Should().Be(messageId);
    }

    [Fact]
    public async Task Naming_somebody_elses_photo_grants_nothing_and_still_sends()
    {
        var (sender, recipient, owner) = (await MemberAsync(), await MemberAsync(), await MemberAsync());

        Api.Authenticate(owner.Token);
        var someoneElses = await UploadAsync();

        Api.Authenticate(sender.Token);
        var conversationId = await OpenConversationAsync(recipient.UserId, "photo-not-theirs");
        await SendPhotoAsync(conversationId, someoneElses, "p-4");

        Api.Authenticate(recipient.Token);

        (await HttpClient.PostAsJsonAsync($"/api/v1/media/{someoneElses}/signed-url", new { variant = "original" }))
            .StatusCode.Should().Be(
                HttpStatusCode.NotFound,
                "sending a message cannot claim a file the sender does not own, so nobody in the "
                + "conversation gains a way to read it");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private sealed record Member(Guid UserId, string Token);

    private async Task<Member> MemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return new Member(auth.User.Id, auth.Tokens.AccessToken);
    }

    private async Task<Guid> OpenConversationAsync(Guid recipientId, string entityId)
    {
        var opened = await HttpClient.PostAsJsonAsync(
            "/api/v1/conversations",
            new
            {
                recipientId,
                context = new { type = "MarketplaceListing", entityId, entityTitle = "A lamp" }
            });

        opened.IsSuccessStatusCode.Should().BeTrue(await opened.Content.ReadAsStringAsync());

        return await DataAsync(opened, data => data.GetProperty("conversationId").GetGuid());
    }

    private async Task<Guid> SendPhotoAsync(Guid conversationId, Guid mediaId, string localId)
    {
        var sent = await HttpClient.PostAsJsonAsync(
            $"/api/v1/conversations/{conversationId}/messages",
            new
            {
                type = "image",
                localId,
                attachment = new
                {
                    attachmentId = Guid.NewGuid(),
                    type = "image",
                    mediaAssetId = mediaId,
                    mimeType = "image/png",
                    sizeBytes = OnePixelPng.Length,
                    width = 1,
                    height = 1
                }
            });

        sent.IsSuccessStatusCode.Should().BeTrue(await sent.Content.ReadAsStringAsync());

        return await DataAsync(sent, data => data.GetProperty("messageId").GetGuid());
    }

    private async Task<Guid> UploadAsync()
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");
        form.Add(new StringContent("image"), "kind");

        var response = await HttpClient.PostAsync("/api/v1/media/uploads/direct", form);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());

        return await DataAsync(response, data =>
            (data.TryGetProperty("mediaId", out var mediaId) ? mediaId : data.GetProperty("id")).GetGuid());
    }

    private static async Task<T> DataAsync<T>(HttpResponseMessage response, Func<JsonElement, T> read)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return read(document.RootElement.GetProperty("data"));
    }

    private static string PathAndQueryOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute.PathAndQuery : url;
}
