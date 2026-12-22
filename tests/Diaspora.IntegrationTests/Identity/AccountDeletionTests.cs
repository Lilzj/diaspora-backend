using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.Verification;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Deleting an account, end to end — 21 Dec 2026. Asking hides the account and signs it out
/// everywhere at once; signing in during the thirty days keeps it; the sweep erases it when the wait
/// ends, unless money or a group with other members is still unsettled, which refuses the request and
/// postpones a due erasure. Over HTTP against the real handlers and database; the erasure itself is
/// recorded rather than run, because Identity's needs a PostgreSQL sequence
/// (<see cref="RecordingAccountErasureService"/>).
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class AccountDeletionTests : PooledIdentityTestBase
{
    private const string Deletion = "/api/v1/privacy/deletion";
    private const string Preview = "/api/v1/privacy/deletion/preview";

    public AccountDeletionTests(CustomWebApplicationFactory factory) : base(factory) { }

    private CapturedAccountDeletionMail Mail => Factory.AccountDeletionMail;

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_wrong_password_is_refused_and_the_account_carries_on()
    {
        var (_, auth) = await SignedInMemberAsync();

        var response = await RequestDeletion("Not-The-Password-1");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK, "nothing was changed");
        (await StoredAsync(auth.User.Id)).IsDeletionScheduled.Should().BeFalse();
    }

    [Fact]
    public async Task Without_the_confirmation_word_the_request_is_refused()
    {
        var (_, auth) = await SignedInMemberAsync();

        var response = await RequestDeletion(confirmation: "yes");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Identity.Account.DeletionNotConfirmed");
        (await StoredAsync(auth.User.Id)).IsDeletionScheduled.Should().BeFalse();
    }

    [Fact]
    public async Task A_sixth_password_inside_fifteen_minutes_is_refused_with_a_wait()
    {
        await SignedInMemberAsync();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            (await RequestDeletion("Not-The-Password-1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // The right password too: the allowance is spent before the password is read.
        var sixth = await RequestDeletion();

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        sixth.Headers.RetryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task An_accepted_request_says_when_and_every_token_refresh_and_device_stops_working()
    {
        var (phone, first) = await RegisterAndVerifyAsync(deviceIdentifier: $"device-a-{Guid.NewGuid():N}");
        var second = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(await Api.LoginAsync(new LoginRequest
        {
            Email = EmailFor(phone),
            Password = ValidPassword
        }));
        Api.Authenticate(first.Tokens.AccessToken);

        var schedule = await DataAsync(await RequestDeletion());

        var scheduledFor = schedule.GetProperty("scheduledFor").GetDateTimeOffset();
        scheduledFor.Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(30), TimeSpan.FromMinutes(5));
        schedule.GetProperty("waitDays").GetInt32().Should().Be(30);
        schedule.GetProperty("message").GetString().Should()
            .StartWith("Your account will be deleted on ").And.EndWith(". Sign in before then to cancel.");
        schedule.GetProperty("results").GetArrayLength().Should().Be(0, "nothing has been erased yet");

        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Api.Authenticate(second.Tokens.AccessToken);
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "every device is signed out");

        Api.ClearAuthentication();
        (await Api.RefreshAsync(first.Tokens.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();
        (await Api.RefreshAsync(second.Tokens.RefreshToken)).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Nobody_can_start_a_conversation_with_a_member_waiting_to_be_deleted()
    {
        var (_, leaving) = await SignedInMemberAsync();
        await DataAsync(await RequestDeletion());

        var (_, sender) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(sender.Tokens.AccessToken);

        var opened = await HttpClient.PostAsJsonAsync("/api/v1/conversations", new
        {
            recipientId = leaving.User.Id,
            context = new { type = "MarketplaceListing", entityId = Guid.NewGuid().ToString(), entityTitle = "A lamp" }
        });

        opened.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await opened.Content.ReadAsStringAsync()).Should().Contain("conversations.recipient_not_found");
    }

    [Fact]
    public async Task The_address_cannot_be_registered_again_during_the_wait()
    {
        var (phone, _) = await SignedInMemberAsync();
        await DataAsync(await RequestDeletion());
        Api.ClearAuthentication();

        var again = await Api.RegisterAsync(RegistrationFor(NextPhoneNumber()) with { Email = EmailFor(phone) });

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync()).Should().Contain("Identity.User.EmailAlreadyRegistered");
    }

    [Fact]
    public async Task The_member_is_emailed_the_date_at_their_confirmed_address()
    {
        var (phone, _) = await SignedInMemberWithConfirmedEmailAsync();

        var scheduledFor = (await DataAsync(await RequestDeletion())).GetProperty("scheduledFor").GetDateTimeOffset();

        var notice = Mail.To(EmailFor(phone)).Should().ContainSingle().Subject;
        notice.Stage.Should().Be(AccountDeletionNoticeStage.Requested);
        notice.DeletesOn.Should().Be(scheduledFor);
    }

    // ── Keeping the account ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Signing_in_during_the_wait_cancels_the_deletion_and_says_so_once()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        var scheduledFor = (await DataAsync(await RequestDeletion())).GetProperty("scheduledFor").GetDateTimeOffset();
        Api.ClearAuthentication();

        var back = await DataAsync(await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));

        var cancelled = back.GetProperty("deletionCancelled");
        cancelled.GetProperty("message").GetString().Should().Be("Welcome back. Your account will not be deleted.");
        // Read back from the store, which keeps a tenth of a millisecond.
        cancelled.GetProperty("wasScheduledFor").GetDateTimeOffset().Should().BeCloseTo(scheduledFor, TimeSpan.FromSeconds(1));

        Api.Authenticate(back.GetProperty("tokens").GetProperty("accessToken").GetString()!);
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredAsync(auth.User.Id)).IsDeletionScheduled.Should().BeFalse();

        var later = await DataAsync(await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));
        later.GetProperty("deletionCancelled").ValueKind.Should().Be(JsonValueKind.Null, "only the sign-in that cancelled it says so");

        Mail.To(EmailFor(phone)).Select(notice => notice.Stage).Should().Equal(
            AccountDeletionNoticeStage.Requested, AccountDeletionNoticeStage.Cancelled);

        var events = await Api.GetSecurityEventsAsync();
        (await events.Content.ReadAsStringAsync()).Should()
            .Contain(nameof(SecurityEventType.AccountDeletionRequested))
            .And.Contain(nameof(SecurityEventType.AccountDeletionCancelled));
    }

    [Fact]
    public async Task A_wrong_password_during_the_wait_cancels_nothing()
    {
        var (phone, auth) = await SignedInMemberAsync();
        await DataAsync(await RequestDeletion());
        Api.ClearAuthentication();

        var wrong = await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = "Not-The-Password-1" });

        wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await StoredAsync(auth.User.Id)).IsDeletionScheduled.Should().BeTrue();
    }

    [Fact]
    public async Task Confirming_the_phone_during_the_wait_cancels_the_deletion_too()
    {
        // A member who never confirmed their phone can sign in and ask; confirming it signs them in
        // without the account check sign-in makes, so it must keep the account the same way.
        var phone = await RegisterAsync();
        var pending = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(await Api.LoginAsync(new LoginRequest
        {
            Email = EmailFor(phone),
            Password = ValidPassword
        }));
        Api.Authenticate(pending.Tokens.AccessToken);
        await DataAsync(await RequestDeletion());
        Api.ClearAuthentication();

        var confirmed = await DataAsync(await Api.VerifyPhoneAsync(new VerifyPhoneRequest
        {
            PhoneNumber = phone,
            Code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification),
            Platform = "Android",
            AppVersion = "1.0.0"
        }));

        confirmed.GetProperty("deletionCancelled").GetProperty("message").GetString()
            .Should().Be("Welcome back. Your account will not be deleted.");
        (await StoredAsync(pending.User.Id)).IsDeletionScheduled.Should().BeFalse();
    }

    // ── What must be settled first ───────────────────────────────────────────────────────────

    [Fact]
    public async Task The_preview_keeps_the_receipt_and_adds_the_wait()
    {
        var (_, auth) = await SignedInMemberAsync();

        var preview = await DataAsync(await HttpClient.GetAsync(Preview));

        preview.GetProperty("userId").GetGuid().Should().Be(auth.User.Id);
        preview.GetProperty("completedAt").ValueKind.Should().Be(JsonValueKind.Null);
        preview.GetProperty("isPreview").GetBoolean().Should().BeTrue();
        preview.GetProperty("results").GetArrayLength().Should().BeGreaterThan(0);
        preview.GetProperty("modulesWithoutErasureProvider").ValueKind.Should().Be(JsonValueKind.Array);
        preview.GetProperty("failures").ValueKind.Should().Be(JsonValueKind.Array);
        preview.GetProperty("isComplete").ValueKind.Should().Be(JsonValueKind.True);

        preview.GetProperty("canRequest").GetBoolean().Should().BeTrue();
        preview.GetProperty("waitDays").GetInt32().Should().Be(30);
        preview.GetProperty("wouldBeDeletedOn").GetDateTimeOffset()
            .Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(30), TimeSpan.FromMinutes(5));
        preview.GetProperty("blockers").GetArrayLength().Should().Be(0);
        (await StoredAsync(auth.User.Id)).IsDeletionScheduled.Should().BeFalse("a preview changes nothing");
    }

    [Fact]
    public async Task Owning_a_community_other_members_belong_to_refuses_the_request_and_the_preview_says_why()
    {
        var (_, auth) = await SignedInMemberAsync();
        var (_, other) = await RegisterAndVerifyAsync();
        var name = await SeedOwnedCommunityAsync(auth.User.Id, other.User.Id);
        Api.Authenticate(auth.Tokens.AccessToken);

        var refused = await RequestDeletion();

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(refused);
        problem.GetProperty("code").GetString().Should().Be("Identity.Account.DeletionBlocked");
        var blocker = problem.GetProperty("blockers").EnumerateArray().Should().ContainSingle().Subject;
        blocker.GetProperty("module").GetString().Should().Be("CommunityProgramme");
        blocker.GetProperty("kind").GetString().Should().Be("OwnsCommunityWithMembers");
        blocker.GetProperty("subjectName").GetString().Should().Be(name);
        (await StoredAsync(auth.User.Id)).IsDeletionScheduled.Should().BeFalse();
        (await Api.GetCurrentUserAsync()).StatusCode.Should().Be(HttpStatusCode.OK, "a refused request signs nobody out");

        var preview = await DataAsync(await HttpClient.GetAsync(Preview));
        preview.GetProperty("canRequest").GetBoolean().Should().BeFalse();
        preview.GetProperty("blockers")[0].GetProperty("kind").GetString().Should().Be("OwnsCommunityWithMembers");
    }

    [Fact]
    public async Task Owning_an_organization_other_members_belong_to_refuses_the_request()
    {
        var (_, owner) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(owner.Tokens.AccessToken);
        var organization = await PublishedOrganizationAsync();
        var (_, member) = await RegisterVerifiedMemberAsync();
        await JoinByInvitationAsync(organization, owner, member);
        Api.Authenticate(owner.Tokens.AccessToken);

        var refused = await RequestDeletion();

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var blocker = (await JsonAsync(refused)).GetProperty("blockers").EnumerateArray().Should().ContainSingle().Subject;
        blocker.GetProperty("module").GetString().Should().Be("CommunityLife");
        blocker.GetProperty("kind").GetString().Should().Be("OwnsOrganizationWithMembers");
        blocker.GetProperty("subjectId").GetGuid().Should().Be(organization);
    }

    /// <summary>
    /// The refusal says that another member has to take the organization over, and that is enough. Asking
    /// them is not: until they say yes, nobody else would be left to run it.
    /// </summary>
    [Fact]
    public async Task Another_member_taking_the_organization_over_lets_its_owner_leave()
    {
        var (_, owner) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(owner.Tokens.AccessToken);
        var organization = await PublishedOrganizationAsync();
        var (_, member) = await RegisterVerifiedMemberAsync();
        var membership = await JoinByInvitationAsync(organization, owner, member);
        Api.Authenticate(owner.Tokens.AccessToken);
        (await RequestDeletion()).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var offers = $"/api/v1/community-life/organizations/{organization}/ownership-offers";
        var offer = await DataAsync(await HttpClient.PostAsJsonAsync(offers, new { membershipId = membership }));
        (await RequestDeletion()).StatusCode.Should().Be(HttpStatusCode.Conflict, "nobody has said yes");

        Api.Authenticate(member.Tokens.AccessToken);
        var accepted = await HttpClient.PostAsync($"{offers}/{offer.GetProperty("offerId").GetGuid()}/accept", null);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());

        Api.Authenticate(owner.Tokens.AccessToken);
        await DataAsync(await RequestDeletion());

        (await StoredAsync(owner.User.Id)).IsDeletionScheduled.Should().BeTrue("the new owner carries it on");
    }

    // ── When the wait ends ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task When_the_wait_ends_the_account_is_erased_once_and_told_at_the_address_it_had()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        await DataAsync(await RequestDeletion());
        await MoveDeletionDateAsync(auth.User.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        await Sweep().RunOnceAsync();

        Factory.Erasures.Count(auth.User.Id).Should().Be(1);

        var erased = await StoredIncludingDeletedAsync(auth.User.Id);
        erased.IsAnonymized.Should().BeTrue();
        erased.DeletionScheduledFor.Should().BeNull();
        (await SecurityEventTypesAsync(auth.User.Id)).Should().Contain(SecurityEventType.AccountErased);

        Mail.To(EmailFor(phone)).Select(notice => notice.Stage).Should().Equal(
            AccountDeletionNoticeStage.Requested, AccountDeletionNoticeStage.Completed);

        Api.ClearAuthentication();
        (await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized, "there is no account at that address any more");

        await Sweep().RunOnceAsync();
        Factory.Erasures.Count(auth.User.Id).Should().Be(1, "an erased account is never erased twice");
    }

    [Fact]
    public async Task A_deletion_not_yet_due_is_left_alone()
    {
        var (_, auth) = await SignedInMemberAsync();
        var scheduledFor = (await DataAsync(await RequestDeletion())).GetProperty("scheduledFor").GetDateTimeOffset();

        await Sweep().RunOnceAsync();

        Factory.Erasures.Count(auth.User.Id).Should().Be(0);
        (await StoredAsync(auth.User.Id)).DeletionScheduledFor.Should().BeCloseTo(scheduledFor, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Something_unsettled_when_the_wait_ends_postpones_the_erasure_and_tells_the_member_what()
    {
        var (phone, auth) = await SignedInMemberWithConfirmedEmailAsync();
        await DataAsync(await RequestDeletion());

        // A community with somebody else in it, in the member's name, after the request was accepted.
        var (_, other) = await RegisterAndVerifyAsync();
        var name = await SeedOwnedCommunityAsync(auth.User.Id, other.User.Id);
        await MoveDeletionDateAsync(auth.User.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        await Sweep().RunOnceAsync();

        Factory.Erasures.Count(auth.User.Id).Should().Be(0, "nothing is erased while a community still needs its owner");

        var stored = await StoredAsync(auth.User.Id);
        stored.DeletionScheduledFor.Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(7), TimeSpan.FromMinutes(5));
        stored.EnsureCanAuthenticate().IsFailure.Should().BeTrue("the account stays hidden");
        (await SecurityEventTypesAsync(auth.User.Id)).Should().Contain(SecurityEventType.AccountDeletionPostponed);

        var notice = Mail.To(EmailFor(phone))[^1];
        notice.Stage.Should().Be(AccountDeletionNoticeStage.Postponed);
        notice.DeletesOn.Should().BeCloseTo(stored.DeletionScheduledFor!.Value, TimeSpan.FromSeconds(1));
        notice.Outstanding.Should().ContainSingle().Which.Should().Contain(name);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private Task<HttpResponseMessage> RequestDeletion(string password = ValidPassword, string confirmation = "DELETE") =>
        HttpClient.PostAsJsonAsync(Deletion, new { currentPassword = password, confirmation });

    private AccountErasureSweep Sweep() =>
        Factory.Services.GetServices<IHostedService>().OfType<AccountErasureSweep>().Single();

    private async Task<(string Phone, AuthenticationResponse Auth)> SignedInMemberAsync()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        Api.Authenticate(auth.Tokens.AccessToken);
        return (phone, auth);
    }

    private async Task<(string Phone, AuthenticationResponse Auth)> SignedInMemberWithConfirmedEmailAsync()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        await ConfirmEmailOnAccountAsync(auth.User.Id);
        Api.Authenticate(auth.Tokens.AccessToken);
        return (phone, auth);
    }

    /// <summary>
    /// Confirms the address on the account in the store. The suite has no email-verification
    /// transport, and the notices go only to a confirmed address.
    /// </summary>
    private async Task ConfirmEmailOnAccountAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = await users.GetByIdAsync(UserId.From(userId));
        user!.ConfirmEmailVerified(user.Email!, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        users.Update(user);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>Puts the end of the wait where a test needs it, as thirty days would.</summary>
    private async Task MoveDeletionDateAsync(Guid userId, DateTimeOffset when)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var id = UserId.From(userId);

        var user = await context.Set<User>().FirstAsync(candidate => candidate.Id == id);
        user.IsDeletionScheduled.Should().BeTrue("only a waiting deletion has a date to move");
        context.Entry(user).Property(nameof(User.DeletionScheduledFor)).CurrentValue = when;

        await context.SaveChangesAsync();
    }

    private async Task<User> StoredAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        return (await users.GetByIdAsync(UserId.From(userId)))!;
    }

    private async Task<User> StoredIncludingDeletedAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var id = UserId.From(userId);

        return await context.Set<User>().IgnoreQueryFilters().AsNoTracking().FirstAsync(user => user.Id == id);
    }

    private async Task<IReadOnlyList<SecurityEventType>> SecurityEventTypesAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var id = UserId.From(userId);

        return await context.Set<SecurityEvent>().IgnoreQueryFilters()
            .Where(entry => entry.UserId == id)
            .Select(entry => entry.Type)
            .ToListAsync();
    }

    /// <summary>
    /// An open community the member founded, with one other member, written through the module's own
    /// repositories: opening a community is a Diaspora administrator's act, and the suite has none.
    /// </summary>
    private async Task<string> SeedOwnedCommunityAsync(Guid ownerId, Guid otherMemberId)
    {
        var name = $"Leaving Leeds {Guid.NewGuid():N}";

        using var scope = Factory.Services.CreateScope();
        var communities = scope.ServiceProvider.GetRequiredService<ICommunityRepository>();
        var memberships = scope.ServiceProvider.GetRequiredService<ICommunityMembershipRepository>();
        var now = DateTimeOffset.UtcNow;

        var community = CommunityAggregate.Propose(
            CommunityId.New(), CommunitySlug.FromName(name).Value, name,
            CommunityType.NationalDiaspora, CommunityVisibility.Public, "NG").Value;
        community.Open().IsSuccess.Should().BeTrue();
        communities.Add(community);

        memberships.Add(CommunityMembership.Found(
            CommunityMembershipId.New(), community, UserId.From(ownerId), now).Value);

        var other = CommunityMembership.Start(
            CommunityMembershipId.New(), community.Id, UserId.From(otherMemberId), CommunityMembershipState.Interested).Value;
        other.Join(community, requiresApproval: false, now).IsSuccess.Should().BeTrue();
        memberships.Add(other);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return name;
    }

    /// <summary>An organization the signed-in member created and published.</summary>
    private async Task<Guid> PublishedOrganizationAsync()
    {
        var created = await DataAsync(await HttpClient.PostAsJsonAsync("/api/v1/community-life/organizations", new
        {
            name = $"Leaving Association {Guid.NewGuid():N}",
            summary = "A body created by the integration suite.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London"
        }));

        var id = created.GetProperty("organizationId").GetGuid();

        var published = await HttpClient.PostAsJsonAsync($"/api/v1/community-life/organizations/{id}/publish", new { });
        published.StatusCode.Should().Be(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());

        return id;
    }

    /// <summary>
    /// The owner invites the member, who accepts: a second current member of the organization. Returns
    /// the membership.
    /// </summary>
    private async Task<Guid> JoinByInvitationAsync(Guid organization, AuthenticationResponse owner, AuthenticationResponse member)
    {
        Api.Authenticate(owner.Tokens.AccessToken);
        var invitation = await DataAsync(await HttpClient.PostAsJsonAsync(
            $"/api/v1/community-life/organizations/{organization}/members/invitations",
            new { memberUserId = member.User.Id, role = "Member" }));

        Api.Authenticate(member.Tokens.AccessToken);
        var membership = invitation.GetProperty("membershipId").GetGuid();
        var accepted = await HttpClient.PostAsJsonAsync(
            $"/api/v1/community-life/organizations/{organization}/members/{membership}/decision",
            new { approve = true });
        accepted.IsSuccessStatusCode.Should().BeTrue(await accepted.Content.ReadAsStringAsync());

        return membership;
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("data").Clone();
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
