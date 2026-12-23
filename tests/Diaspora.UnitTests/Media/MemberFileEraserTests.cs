using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Infrastructure.Platform;
using Diaspora.Modules.Media.Infrastructure.Privacy;
using Diaspora.Modules.Media.Options;
using Diaspora.Modules.Media.Persistence.Repositories;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// Deleting the files another module names by reference, for the erasure of the member who uploaded them — 23 Dec
/// 2026, PR 6.
/// <para>
/// A reference is what a client sent, so what it leads to is looked at before anything is deleted: whose upload it
/// is, and whether other people keep it. What Trust does with this is <c>TrustPrivacyTests</c>' to show.
/// </para>
/// </summary>
public sealed class MemberFileEraserTests : IDisposable
{
    private readonly MediaErasureTestHost _host = new();
    private readonly UserId _member = UserId.New();

    [Fact]
    public async Task Their_file_goes_whichever_way_it_is_named_and_a_second_run_finds_none()
    {
        var passport = _host.Asset(uploader: _member, kind: MediaKind.VerificationDocument);
        var selfie = _host.Asset(uploader: _member);
        var permit = _host.Asset(uploader: _member, kind: MediaKind.VerificationDocument);
        _host.Seed(passport, selfie, permit);

        string[] references =
        [
            Reference(passport), selfie.Id.Value.ToString(), permit.Location.Key.Value,

            // The same three again. A check and an appeal can name one file.
            passport.Location.Key.Value, Reference(selfie), Reference(permit)
        ];

        (await EraseAsync(references)).Should().Be(3);

        _host.AssetRows().Should().Be(0);
        _host.Storage.DeletedPrefixes.Should().BeEquivalentTo(
            new[] { passport, selfie, permit }.Select(asset => asset.Location.Key.Prefix));

        (await EraseAsync(references)).Should().Be(0);
    }

    [Fact]
    public async Task Somebody_elses_file_stays_whichever_way_it_is_named()
    {
        var theirs = _host.Asset(uploader: UserId.New(), kind: MediaKind.VerificationDocument);
        _host.Seed(theirs);
        var preview = StorageKey.ForVariant(
            theirs.Location.Key, MediaVariantPurpose.Thumbnail, FileExtension.FromFileName("thumbnail.webp"));
        _host.Storage.Objects.Add(theirs.Location.Key.Value);
        _host.Storage.Objects.Add(preview.Value);

        (await EraseAsync(
                Reference(theirs), theirs.Id.Value.ToString(), theirs.Location.Key.Value, preview.Value))
            .Should().Be(0);

        _host.AssetRows().Should().Be(1);
        _host.Storage.DeletedPrefixes.Should().BeEmpty();
        _host.Storage.Objects.Should().HaveCount(2, "a name that leads to a row is held to what the row says");
    }

    /// <summary>
    /// One file can be sent twice: as the proof and as the logo. What it is attached to decides, as it does when the
    /// whole account goes, and what was attached as proof is shown to nobody.
    /// </summary>
    [Fact]
    public async Task What_other_people_keep_stays_and_what_was_only_ever_evidence_goes()
    {
        var logo = _host.Asset(Owner(MediaOwnerType.Organization), uploader: _member);
        var photo = _host.Asset(Owner(MediaOwnerType.Message), uploader: _member);
        var certificate = _host.Asset(uploader: _member);
        certificate.AttachTo(Owner(MediaOwnerType.Organization), MediaReferenceRoles.VerificationEvidence)
            .IsSuccess.Should().BeTrue();
        _host.Seed(logo, photo, certificate);

        (await EraseAsync(Reference(logo), Reference(photo), Reference(certificate))).Should().Be(1);

        _host.Storage.DeletedPrefixes.Should().Equal(certificate.Location.Key.Prefix);
        _host.AssetRows().Should().Be(2);
    }

    /// <summary>One written through the platform's storage service has a name and no row.</summary>
    [Fact]
    public async Task A_file_nothing_records_goes_by_its_name()
    {
        _host.Storage.Objects.Add("verification/2026/passport.jpg");
        _host.Storage.Objects.Add("verification/2026/selfie.jpg");

        (await EraseAsync("verification/2026/passport.jpg", "verification/2026/gone-already.jpg")).Should().Be(1);

        _host.Storage.Objects.Should().Equal("verification/2026/selfie.jpg");
        (await EraseAsync("verification/2026/passport.jpg")).Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("media:not-an-identifier")]
    [InlineData("../passport.jpg")]
    [InlineData("https://example.com/passport.jpg")]
    [InlineData("uploads/7c1b7f5e6d2a4f0c9a3e5b1d2c4f6a80/part-000001")]
    public async Task What_leads_to_no_file_of_its_own_is_passed_over(string reference)
    {
        _host.Storage.Objects.Add(reference);

        (await EraseAsync(reference)).Should().Be(0);

        _host.Storage.Objects.Should().Equal(reference);
    }

    [Fact]
    public async Task Nothing_is_deleted_while_one_file_is_out_of_reach()
    {
        var here = _host.Asset(uploader: _member);
        var elsewhere = _host.Asset(uploader: _member, provider: "retired-bucket");
        _host.Seed(here, elsewhere);
        _host.Storage.Objects.Add("verification/passport.jpg");

        var erasing = () => EraseAsync(Reference(here), Reference(elsewhere), "verification/passport.jpg");

        (await erasing.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain("retired-bucket");
        _host.AssetRows().Should().Be(2);
        _host.Storage.DeletedPrefixes.Should().BeEmpty();
        _host.Storage.Objects.Should().ContainSingle();
    }

    public void Dispose() => _host.Dispose();

    /// <summary>As the module composes it, saved as its caller saves.</summary>
    private async Task<int> EraseAsync(params string[] references)
    {
        using var context = _host.NewContext();
        var options = Options.Create(
            new MediaStorageOptions { DefaultProvider = RecordingStorageProvider.ProviderName });

        var deleted = await new MemberFileEraser(
                new MediaAssetRepository(context),
                _host.Eraser(context),
                new StorageProviderRegistry([_host.Storage], options),
                options)
            .EraseUploadedByAsync(_member.Value, references);

        await context.SaveChangesAsync();

        return deleted;
    }

    private static string Reference(MediaAsset asset) =>
        $"{MediaStorageService.MediaReferencePrefix}{asset.Id.Value:N}";

    private static MediaOwner Owner(MediaOwnerType type) => MediaOwner.Create(type, Guid.NewGuid());
}
