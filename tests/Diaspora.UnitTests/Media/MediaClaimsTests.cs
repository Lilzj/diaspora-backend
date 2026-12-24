using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Persistence.Repositories;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// Files claimed with the row that names them, 23 Dec 2026: every one of them or none, only the member's own, and not
/// before the caller saves.
/// </summary>
public sealed class MediaClaimsTests : IDisposable
{
    private static readonly UserId Member = UserId.New();

    private readonly MediaErasureTestHost _host = new();
    private readonly MediaOwner _page = MediaOwner.Create(MediaOwnerType.SellerProfile, Guid.NewGuid());

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Every_file_is_claimed_as_what_it_is_when_the_caller_saves()
    {
        var logo = Stored(Member);
        var banner = Stored(Member);

        using (var context = _host.NewContext())
        {
            (await ClaimAsync(context, (logo, "logo"), (banner, "banner"))).IsSuccess.Should().BeTrue();
            Held(logo).Should().Be((MediaOwner.Unassigned, null), "the caller has not saved its row yet");

            await context.SaveChangesAsync();
        }

        Held(logo).Should().Be((_page, "logo"));
        Held(banner).Should().Be((_page, "banner"), "two files of one owner are two rows that each say so");
    }

    [Fact]
    public async Task One_file_that_is_not_the_members_or_is_gone_refuses_them_all()
    {
        var own = Stored(Member);
        var theirs = Stored(UserId.New());

        foreach (var refused in new[] { theirs, Guid.NewGuid() })
        {
            using var context = _host.NewContext();

            (await ClaimAsync(context, (own, "logo"), (refused, "banner"))).Error
                .Should().Be(MediaErrors.NamedFileNotFound, "whose it is, or whether it is, is not said");

            await context.SaveChangesAsync();
        }

        Held(own).Should().Be((MediaOwner.Unassigned, null));
        Held(theirs).Should().Be((MediaOwner.Unassigned, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_something_else_holds_stays_there(bool sharing)
    {
        var listing = MediaOwner.Create(MediaOwnerType.MarketplaceListing, Guid.NewGuid());
        var photo = Stored(Member, listing);
        var own = Stored(Member);

        using (var context = _host.NewContext())
        {
            var claimed = await ClaimAsync(context, sharing, (photo, "logo"), (own, "banner"));

            claimed.IsSuccess.Should().Be(sharing);
            claimed.Error.Should().Be(sharing ? Error.None : MediaErrors.NamedFileInUse);

            await context.SaveChangesAsync();
        }

        Held(photo).Owner.Should().Be(listing);
        Held(own).Owner.Should().Be(sharing ? _page : MediaOwner.Unassigned);
    }

    /// <summary>Not even what shares its files with something else gets it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_photo_that_was_uploaded_for_an_appeal_is_on_no_page(bool sharing)
    {
        var photo = _host.Asset(uploader: Member);
        photo.KeepForAppeal();
        _host.Seed(photo);
        var own = Stored(Member);

        using (var context = _host.NewContext())
        {
            (await ClaimAsync(context, sharing, (photo.Id.Value, "logo"), (own, "banner"))).Error
                .Should().Be(MediaErrors.NamedFileInUse);

            await context.SaveChangesAsync();
        }

        Held(photo.Id.Value).Should().Be((MediaOwner.Unassigned, MediaReferenceRoles.Appeal));
        Held(own).Should().Be((MediaOwner.Unassigned, null), "every one of them or none");
    }

    [Fact]
    public async Task What_a_row_does_not_name_any_more_is_let_go_of()
    {
        var old = Stored(Member, _page);
        var current = Stored(Member, _page);
        var another = Stored(Member, MediaOwner.Create(MediaOwnerType.SellerProfile, Guid.NewGuid()));

        using (var context = _host.NewContext())
        {
            (await Claims(context).ReleaseAsync(_page, [current])).Should().Be(1);

            await context.SaveChangesAsync();
        }

        Held(old).Should().Be((MediaOwner.Unassigned, null));
        Held(current).Owner.Should().Be(_page);
        Held(another).Owner.IsAssigned.Should().BeTrue("it is on somebody else's page");
    }

    private Task<Result> ClaimAsync(DiasporaDbContext context, params (Guid File, string Role)[] files) =>
        ClaimAsync(context, sharing: false, files);

    private Task<Result> ClaimAsync(DiasporaDbContext context, bool sharing, params (Guid File, string Role)[] files) =>
        Claims(context).ClaimAsync(Member, _page, files.ToDictionary(file => file.File, file => file.Role), sharing);

    private MediaClaims Claims(DiasporaDbContext context) => new(new MediaAssetRepository(context), _host.Clock);

    private Guid Stored(UserId uploader, MediaOwner? owner = null)
    {
        var asset = _host.Asset(owner, uploader: uploader);
        _host.Seed(asset);

        return asset.Id.Value;
    }

    private (MediaOwner Owner, string? Role) Held(Guid file)
    {
        using var context = _host.NewContext();
        var asset = context.Set<MediaAsset>().Single(row => row.Id == MediaId.From(file));

        return (asset.Owner, asset.Role);
    }
}
