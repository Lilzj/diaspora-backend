using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Modules.Media.Options;
using Diaspora.Modules.Media;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// Who gets the bytes.
/// </summary>
/// <remarks>
/// <para>
/// Written after UAT-121, in which <b>no listing photograph on the platform was visible to
/// anyone</b> — not to a buyer, not to a prospective tenant, and not even to the seller who
/// uploaded it, on a listing that could not have been published without a photograph. The guard
/// had no tests at all; 188 media tests passed throughout.
/// </para>
/// <para>
/// Two rules are load-bearing here and each is asserted from both directions. A vertical may
/// <em>widen</em> a read — that is the fix. A vertical may not widen anything else: not past
/// quarantine, not past deletion, not past an unscanned file, and not into management. A test
/// that only proved the first would have shipped a hole.
/// </para>
/// </remarks>
public sealed class MediaAccessGuardTests
{
    private static readonly UserId Uploader = UserId.New();
    private static readonly UserId Stranger = UserId.New();
    private static readonly Guid Listing = Guid.NewGuid();

    // ── The defect: a published listing's photograph ────────────────────────

    [Fact]
    public async Task Without_a_policy_a_stranger_cannot_read_an_attached_private_asset()
    {
        // Media's own default, and the correct one. This is the state every listing photograph
        // was in: attached, private, and refused to everybody but its uploader.
        var guard = Guard(caller: Stranger);

        var result = await guard.CanReadContentAsync(AttachedAsset());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MediaErrorCodes.AssetNotFound);
    }

    [Fact]
    public async Task A_vertical_that_grants_makes_the_photograph_readable()
    {
        // The whole of UAT-121 in one assertion. `Allow` was declared, documented as "the
        // vertical grants access on its own authority", and never read — the guard only ever
        // looked at `IsDenial`, so `Allow` and `Abstain` were the same value.
        var guard = Guard(
            caller: Stranger,
            policy: new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Allow()));

        var result = await guard.CanReadContentAsync(AttachedAsset());

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task An_abstention_leaves_the_refusal_standing()
    {
        // The distinction that makes `Allow` meaningful: a policy with no opinion must not read
        // as a grant, or every vertical would silently publish everything it owns.
        var guard = Guard(
            caller: Stranger,
            policy: new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Abstain()));

        var result = await guard.CanReadContentAsync(AttachedAsset());

        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task A_denial_is_final_even_for_the_uploader()
    {
        // Deny still wins outright. A vertical that has withdrawn something can take its images
        // down from under the member who uploaded them.
        var guard = Guard(
            caller: Uploader,
            policy: new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Deny()));

        var result = await guard.CanReadContentAsync(AttachedAsset());

        result.IsFailure.Should().BeTrue();
    }

    // ── What a grant cannot reach ───────────────────────────────────────────

    [Fact]
    public async Task A_grant_cannot_serve_a_quarantined_file()
    {
        var guard = Guard(
            caller: Stranger,
            policy: new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Allow()));

        var result = await guard.CanReadContentAsync(QuarantinedAsset());

        // Nor is whoever sees the listing told that its photograph was withheld.
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MediaErrorCodes.AssetNotFound);
    }

    [Fact]
    public async Task A_grant_cannot_describe_a_quarantined_file()
    {
        // Its name and what was written under it are withheld with it. The vertical knows that the listing may be
        // seen, and not that this photograph was taken off it.
        var policy = new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Allow());

        foreach (var caller in new[] { null, Stranger, Uploader })
        {
            (await Guard(caller, policy).CanReadMetadataAsync(QuarantinedAsset())).IsFailure.Should().BeTrue();
        }

        (await Guard(Stranger, policy, [MediaPermissions.Administer]).CanReadMetadataAsync(QuarantinedAsset()))
            .IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task A_grant_cannot_serve_an_unscanned_file()
    {
        // "Not scanned" is not "clean". A vertical saying the listing is public says nothing
        // about whether the bytes have been proven safe.
        var asset = Attach(NewAsset());

        var guard = Guard(
            caller: Stranger,
            policy: new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Allow()));

        var result = await guard.CanReadContentAsync(asset);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MediaErrorCodes.AssetNotReady);
    }

    [Fact]
    public async Task A_grant_cannot_hand_a_stranger_management_of_someone_elses_file()
    {
        // Seeing a listing is not a reason to be able to delete its pictures. Ownership is
        // checked before a policy is consulted, and the grant path is read-only besides.
        var guard = Guard(
            caller: Stranger,
            policy: new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Allow()));

        var result = await guard.CanManageAsync(AttachedAsset());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MediaErrorCodes.AssetNotFound);
    }

    [Fact]
    public async Task A_policy_for_a_different_owner_type_is_not_consulted()
    {
        // The registry resolves by owner type. A housing policy must not decide a marketplace
        // photograph, however permissive it is.
        var guard = Guard(
            caller: Stranger,
            policy: new FakePolicy(MediaOwnerType.HousingListing, MediaAccessDecision.Allow()));

        var result = await guard.CanReadContentAsync(AttachedAsset());

        result.IsFailure.Should().BeTrue();
    }

    // ── What a refusal says (23 Dec 2026) ───────────────────────────────────

    [Fact]
    public async Task To_somebody_who_does_not_know_of_a_file_there_is_none()
    {
        foreach (var asset in new[] { AttachedAsset(), Attach(NewAsset()), QuarantinedAsset() })
        {
            foreach (var guard in new[] { Guard(Stranger), Guard(caller: null) })
            {
                (await guard.CanReadMetadataAsync(asset)).Error.Should().Be(MediaErrors.AssetNotFound);
                (await guard.CanReadContentAsync(asset)).Error.Should().Be(MediaErrors.AssetNotFound);
                (await guard.CanManageAsync(asset)).Error.Should().Be(MediaErrors.AssetNotFound);
            }
        }
    }

    [Fact]
    public async Task Its_uploader_and_staff_are_told_why()
    {
        // The uploader has it in their library and staff read any record, so neither learns from the refusal that
        // the file is there.
        var staff = Guard(Stranger, permissions: [MediaPermissions.Administer]);

        (await Guard(Uploader).CanReadContentAsync(QuarantinedAsset())).Error.Should().Be(MediaErrors.AssetQuarantined);
        (await staff.CanReadContentAsync(QuarantinedAsset())).Error.Should().Be(MediaErrors.AssetQuarantined);
        (await staff.CanReadContentAsync(Attach(NewAsset()))).Error.Should().Be(MediaErrors.AssetNotReady);
        (await staff.CanReadContentAsync(AttachedAsset())).Error.Should().Be(MediaErrors.AssetAccessDenied);
        (await staff.CanManageAsync(AttachedAsset())).Error.Should().Be(MediaErrors.OwnershipRequired);
    }

    // ── Redeeming a signed link ─────────────────────────────────────────────

    [Fact]
    public async Task A_verified_signature_serves_a_private_asset_to_an_anonymous_request()
    {
        // The second half of UAT-121. An `<img src>` sends no Authorization header, so the
        // request that redeems a signed URL is anonymous by construction. The guard used to
        // re-derive the caller from that request — nobody — and refuse, which meant every signed
        // URL for a private asset answered 403, including one the owner had just minted.
        var guard = Guard(caller: null);

        var result = await guard.CanServeSignedAsync(AttachedAsset(), audience: null);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task A_signature_does_not_survive_quarantine()
    {
        // What a signature cannot vouch for is what happened after it was minted. This is the
        // property a provider-presigned URL cannot offer, and the reason the module signs its own.
        var asset = AttachedAsset();
        asset.RecordScan(VirusScanResult.Infected("test", "EICAR", DateTimeOffset.UnixEpoch));

        var result = await Guard(caller: null).CanServeSignedAsync(asset, audience: null);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MediaErrorCodes.AssetNotFound);
    }

    [Fact]
    public async Task A_signature_does_not_survive_the_vertical_withdrawing_the_listing()
    {
        var guard = Guard(
            caller: null,
            policy: new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Deny()));

        var result = await guard.CanServeSignedAsync(AttachedAsset(), audience: null);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MediaErrorCodes.AssetNotFound);
    }

    [Fact]
    public async Task A_link_tells_its_holder_to_wait_only_for_what_will_open()
    {
        // A link is passed on, so its holder may be anybody. Whoever will see the file once it is cleared can wait
        // for it. One that its vertical has withdrawn meanwhile is gone for them, cleared or not.
        var waiting = Attach(NewAsset());
        var withdrawn = new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Deny());

        (await Guard(caller: null).CanServeSignedAsync(waiting, audience: null)).Error.Should().Be(MediaErrors.AssetNotReady);
        (await Guard(caller: null, withdrawn).CanServeSignedAsync(waiting, audience: null)).Error.Should().Be(MediaErrors.AssetNotFound);
        (await Guard(Uploader, withdrawn).CanServeSignedAsync(waiting, audience: null)).Error.Should().Be(MediaErrors.AssetAccessDenied);
    }

    [Fact]
    public async Task An_audience_bound_token_carries_the_uploaders_unscanned_allowance()
    {
        // A member who has just uploaded a photograph sees it before the scanner has run. That
        // allowance has to follow the token rather than the request, because the request that
        // fetches the image has no identity on it at all.
        var asset = Attach(NewAsset());

        var servable = Guard(caller: null).CanServeBytes(asset, Uploader);
        var refused = Guard(caller: null).CanServeBytes(asset, Stranger);

        servable.IsSuccess.Should().BeTrue();
        refused.IsFailure.Should().BeTrue();
    }

    // ── Staff (7 Nov 2026) ──────────────────────────────────────────────────

    [Fact]
    public async Task A_moderator_cannot_manage_a_members_file()
    {
        // `media:administer` used to pass this check outright, so a moderator could delete, edit,
        // re-attach or reorder any member's file through the member's own routes. Staff now act
        // through the moderation route, and the management check refuses them as it refuses anyone
        // who did not upload the file.
        var guard = Guard(caller: Stranger, permissions: [MediaPermissions.Administer]);

        var result = await guard.CanManageAsync(AttachedAsset());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(MediaErrorCodes.AssetOwnershipRequired);
    }

    [Fact]
    public async Task A_moderator_still_reads_a_members_file_record()
    {
        // The read half stays: a moderator investigating a report has to see what was uploaded,
        // by whom and when.
        var guard = Guard(caller: Stranger, permissions: [MediaPermissions.Administer]);

        var result = await guard.CanReadMetadataAsync(AttachedAsset());

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task The_uploader_still_manages_their_own_file()
    {
        var result = await Guard(caller: Uploader).CanManageAsync(AttachedAsset());

        result.IsSuccess.Should().BeTrue();
    }

    // ── The thing that files belong to ──────────────────────────────────────

    [Fact]
    public async Task Whoever_a_vertical_says_may_change_a_thing_arranges_its_files()
    {
        var policy = Substitute.For<IMediaAccessPolicy>();
        policy.OwnerType.Returns(MediaOwnerType.MarketplaceListing);
        policy.CanManageOwnerAsync(Listing, Arg.Any<CancellationToken>()).Returns(true);

        var guard = Guard(Stranger, policy);

        (await ArrangesAsync(guard, MediaOwnerType.MarketplaceListing, Listing)).Should().BeTrue();
        (await ArrangesAsync(guard, MediaOwnerType.MarketplaceListing, Guid.NewGuid())).Should().BeFalse();
        (await ArrangesAsync(guard, MediaOwnerType.HousingListing, Listing)).Should().BeFalse("nobody answered for it");
    }

    [Fact]
    public async Task A_client_names_what_it_may_change_or_nothing_and_hears_one_refusal()
    {
        var policy = Substitute.For<IMediaAccessPolicy>();
        policy.OwnerType.Returns(MediaOwnerType.MarketplaceListing);
        policy.CanManageOwnerAsync(Listing, Arg.Any<CancellationToken>()).Returns(true);

        var gate = new MediaOwnerGate(Guard(Stranger, policy));

        (await gate.ResolveAsync(null, null)).Value.IsAssigned.Should().BeFalse("an upload need not belong to anything yet");
        (await gate.ResolveAsync("marketplaceListing", Listing)).Value
            .Should().Be(MediaOwner.Create(MediaOwnerType.MarketplaceListing, Listing));

        // Somebody else's or none at all, a kind that nobody answers for, and another member's profile.
        foreach (var (type, id) in new[]
                 {
                     ("marketplaceListing", Guid.NewGuid()), ("housingListing", Listing), ("userProfile", Uploader.Value)
                 })
        {
            (await gate.ResolveAsync(type, id)).Error.Should().Be(MediaErrors.ReferenceOwnerInvalid);
        }
    }

    [Fact]
    public async Task Letting_somebody_see_a_thing_does_not_let_them_arrange_its_files()
    {
        // This one says nothing of who may change it, so the answer is the seam's own: nobody.
        var guard = Guard(Stranger, new FakePolicy(MediaOwnerType.MarketplaceListing, MediaAccessDecision.Allow()));

        (await ArrangesAsync(guard, MediaOwnerType.MarketplaceListing, Listing)).Should().BeFalse();
    }

    [Fact]
    public async Task A_profile_is_its_members_alone()
    {
        (await ArrangesAsync(Guard(Uploader), MediaOwnerType.UserProfile, Uploader.Value)).Should().BeTrue();
        (await ArrangesAsync(Guard(Stranger), MediaOwnerType.UserProfile, Uploader.Value)).Should().BeFalse();
        (await ArrangesAsync(Guard(caller: null), MediaOwnerType.UserProfile, Uploader.Value)).Should().BeFalse();
    }

    [Fact]
    public async Task A_moderator_does_not_arrange_a_members_files()
    {
        var guard = Guard(caller: Stranger, permissions: [MediaPermissions.Administer]);

        (await ArrangesAsync(guard, MediaOwnerType.UserProfile, Uploader.Value)).Should().BeFalse();
        (await ArrangesAsync(guard, MediaOwnerType.MarketplaceListing, Listing)).Should().BeFalse();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static async Task<bool> ArrangesAsync(MediaAccessGuard guard, MediaOwnerType type, Guid id) =>
        (await guard.CanManageOwnerAsync(MediaOwner.Create(type, id))).IsSuccess;

    private static MediaAccessGuard Guard(
        UserId? caller, IMediaAccessPolicy? policy = null, string[]? permissions = null)
    {
        var currentUser = Substitute.For<ICurrentUser>();
        currentUser.UserId.Returns(caller);
        currentUser.Permissions.Returns(permissions ?? []);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(DateTimeOffset.UnixEpoch.AddYears(56));

        return new MediaAccessGuard(
            new MediaAccessPolicyRegistry(policy is null ? [] : [policy]),
            currentUser,
            clock,
            Options.Create(new MediaSecurityOptions()));
    }

    /// <summary>The same photograph, once a scanner flagged it.</summary>
    private static MediaAsset QuarantinedAsset()
    {
        var asset = AttachedAsset();
        asset.RecordScan(VirusScanResult.Infected("test", "EICAR", DateTimeOffset.UnixEpoch));
        return asset;
    }

    /// <summary>A scanned, ready, private photograph attached to a marketplace listing.</summary>
    private static MediaAsset AttachedAsset()
    {
        var asset = NewAsset();
        asset.RecordScan(VirusScanResult.Clean("test", DateTimeOffset.UnixEpoch));
        asset.MarkReady();
        return Attach(asset);
    }

    private static MediaAsset Attach(MediaAsset asset)
    {
        asset.AttachTo(
            MediaOwner.Create(MediaOwnerType.MarketplaceListing, Listing),
            MediaReferenceRoles.Gallery);

        return asset;
    }

    private static MediaAsset NewAsset() =>
        MediaAsset.Record(
            MediaId.New(),
            Uploader,
            MediaKind.Image,
            StorageLocation.Create(
                "filesystem",
                "diaspora-media",
                StorageKey.ForOriginal(
                    MediaKind.Image,
                    Guid.NewGuid(),
                    FileExtension.TryCreate("jpg").Value,
                    DateTimeOffset.UnixEpoch)),
            MediaContentType.Create("image/jpeg"),
            SafeFileName.Create("photo.jpg"),
            ByteSize.FromBytes(1024),
            ContentHash.Compute("photo"u8)).Value;
}
