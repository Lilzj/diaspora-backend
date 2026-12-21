using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.IntegrationTests.Modules;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// "Deleted member", where an erased member still appears — 21 Dec 2026 (owner's decisions 3 and 4).
/// <para>
/// An erased account is anonymised and soft-deleted, and the member port read through the soft-delete
/// filter, so an erased member resolved to nobody: Community showed no name and Conversations "Unknown"
/// beside messages the other person had kept on purpose. Now the port answers "Deleted member", with no
/// photo and the erased flag — and a conversation still cannot be started with them, nor with a member
/// who is waiting to be deleted, who is still not answered at all.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class DeletedMemberTests : PooledIdentityTestBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public DeletedMemberTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task An_erased_member_is_named_Deleted_member_with_no_photo_and_says_so()
    {
        var (_, member) = await RegisterVerifiedMemberAsync();

        await Factory.EraseAccountAsync(member.User.Id);

        var profiles = await ResolveAsync(member.User.Id);

        profiles.Should().ContainKey(member.User.Id, "an erased member is somebody who was here");

        var profile = profiles[member.User.Id];
        profile.DisplayName.Should().Be("Deleted member");
        profile.IsErased.Should().BeTrue();
        profile.AvatarUrl.Should().BeNull();
        profile.IsVerified.Should().BeFalse();
        profile.CountryOfResidence.Should().BeNull();
    }

    [Fact]
    public async Task A_member_waiting_to_be_deleted_is_still_absent()
    {
        var (_, member) = await RegisterAndVerifyAsync();
        Api.Authenticate(member.Tokens.AccessToken);

        var requested = await HttpClient.PostAsJsonAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" });
        requested.StatusCode.Should().Be(HttpStatusCode.OK, await requested.Content.ReadAsStringAsync());

        (await ResolveAsync(member.User.Id)).Should().NotContainKey(
            member.User.Id, "the account disappears when the deletion is asked for, and comes back at sign-in");
    }

    [Fact]
    public async Task Nobody_can_start_a_conversation_with_an_erased_member()
    {
        var (_, erased) = await RegisterAndVerifyAsync();
        await Factory.EraseAccountAsync(erased.User.Id);

        var (_, sender) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(sender.Tokens.AccessToken);

        var opened = await OpenConversationAsync(erased.User.Id, $"listing-{Guid.NewGuid():N}");

        opened.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await opened.Content.ReadAsStringAsync()).Should().Contain("conversations.recipient_not_found");
    }

    [Fact]
    public async Task The_member_who_kept_the_conversation_sees_Deleted_member_where_Unknown_used_to_be()
    {
        var (_, leaving) = await RegisterAndVerifyAsync();
        var (_, keeper) = await RegisterAndVerifyAsync();
        Api.Authenticate(keeper.Tokens.AccessToken);

        var opened = await IdentityApiClient.ReadDataAsync<ConversationShape>(
            await OpenConversationAsync(leaving.User.Id, $"listing-{Guid.NewGuid():N}"));

        await Factory.EraseAccountAsync(leaving.User.Id);

        var kept = await IdentityApiClient.ReadDataAsync<ConversationDetailShape>(
            await HttpClient.GetAsync($"/api/v1/conversations/{opened.ConversationId}"));

        var participant = kept.Conversation.Participants
            .Should().ContainSingle(row => row.UserId == leaving.User.Id).Subject;
        participant.DisplayName.Should().Be("Deleted member");
        participant.AvatarUrl.Should().BeNull();
    }

    private async Task<IReadOnlyDictionary<Guid, MemberProfile>> ResolveAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IMemberProfileService>()
            .ResolveAsync([UserId.From(userId)]);
    }

    /// <summary>One conversation as its page reads it: the conversation, and its messages beside it.</summary>
    private sealed record ConversationDetailShape(ConversationShape Conversation);

    private Task<HttpResponseMessage> OpenConversationAsync(Guid recipientId, string entityId) =>
        HttpClient.PostAsJsonAsync(
            "/api/v1/conversations",
            new
            {
                recipientId,
                context = new { type = "MarketplaceListing", entityId, entityTitle = "A lamp" }
            },
            JsonOptions);
}
