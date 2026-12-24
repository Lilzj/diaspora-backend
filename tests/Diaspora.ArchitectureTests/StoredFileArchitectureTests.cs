using System.Text.RegularExpressions;
using Diaspora.Modules.Media.Application.Assets;
using Diaspora.Modules.Media.Integration;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// Every stored field that names a file, in every module, and what keeps that file.
/// <para>
/// Media deletes an upload that nothing has claimed after 48 hours. Storing its identifier claims nothing: the save
/// succeeds, the picture shows, and two days later it is gone, without an error anywhere. Seven modules stored files
/// like that until 23 Dec 2026.
/// </para>
/// <para>
/// So a new field of this kind fails here until somebody has decided about it. Either the file is claimed in the save
/// that stores the row, through <see cref="IFileClaims"/>, and the field is added to <see cref="Claimed"/>. Or
/// <see cref="NotClaimed"/> says why nothing claims it.
/// </para>
/// <para>
/// <b>What this does not see.</b> A field is found by its type or its name. One whose name says nothing about a file is
/// missed, and so is an identifier inside a stored document, such as an earlier version of a guide. And a class that
/// claims can still be left out on one of the ways to a field. That the file is there after two days is for each
/// module's own tests to show, with <c>Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, …)</c>.
/// </para>
/// </summary>
public sealed partial class StoredFileArchitectureTests
{
    /// <param name="By">The class that claims the files these fields name.</param>
    /// <param name="Fields">The module, the entity, the way from it, and the property.</param>
    private sealed record Claimer(string By, params string[] Fields);

    /// <param name="Why">Why nothing claims the files these fields name.</param>
    /// <param name="Fields">The module, the entity, the way from it, and the property.</param>
    private sealed record Exemption(string Why, params string[] Fields);

    private static readonly Claimer[] Claimed =
    [
        new("MediaAttachmentClaimer",
            "Community: Comment.AttachmentMediaId",
            "Community: CommunityPost.Attachments.MediaId",
            "Community: CommunityPost.Poll.Options.ImageMediaId"),

        new("CommunityLifeMediaClaimer",
            "CommunityLife: CommunityEvent.MediaReferences.MediaId",
            "CommunityLife: Organization.MediaReferences.MediaId"),

        new("ConversationMediaClaimer",
            "Conversations: ConversationMessage.Attachment.MediaAssetId",
            "Conversations: ConversationMessage.Attachment.ThumbnailMediaId"),

        new("CreatorCoverWriter",
            "Creator: CreatorProfile.CoverImageUrl"),

        new("GrantFileClaimer",
            "Creator: GrantApplication.Attachments.Reference"),

        new("ProfileController",
            "Domain: User.Avatar"),

        new("FundraiserPictureClaimer",
            "Financial: Campaign.CoverImageReference",
            "Financial: Campaign.Gallery",
            "Financial: CampaignUpdate.MediaReferences"),

        new("GuideMediaClaimer",
            "Guides: Guide.MediaReferences.MediaId",
            "Guides: Guide.Sections.Blocks.MediaId"),

        new("HousingMediaClaimer",
            "Housing: HousingListing.MediaReferences.MediaId",
            "Housing: LandlordProfile.LogoMediaId"),

        new("JobMediaClaimer",
            "Jobs: EmployerProfile.Branding.CoverMediaId",
            "Jobs: EmployerProfile.Branding.LogoMediaId",
            "Jobs: JobApplication.Attachments.MediaId",
            "Jobs: JobPosting.MediaReferences.MediaId"),

        new("MarketplaceMediaClaimer",
            "Marketplace: MarketplaceListing.MediaReferences.MediaId",
            "Marketplace: SellerProfile.BannerMediaId",
            "Marketplace: SellerProfile.LogoMediaId"),

        new("ProviderMediaClaimer",
            "Providers: Provider.Gallery.MediaId",
            "Providers: Provider.Profile.CoverMediaId",
            "Providers: Provider.Profile.LogoMediaId"),

        new("ReviewFiles",
            "Trust: Appeal._evidenceKeys",
            "Trust: VerificationDocument.MediaId",
            "Trust: VerificationDocument.StorageKey",
            "Trust: VerificationRequest.SelfieStorageKey"),
    ];

    private static readonly Exemption[] NotClaimed =
    [
        // Whoever adds a screen or a caller that fills one of these claims the file with it, and moves the line up.
        new("neither the app nor the staff website sends one: only a call to the API can, and its file is deleted",
            "CommunityLife: CommunityEvent.Speakers.PhotoMediaId",
            "CommunityLife: Organization.Leaders.PhotoMediaId",
            "CommunityProgramme: CommunityAnnouncement.Media.MediaId",
            "Financial: AdCampaign.CreativeMediaId",
            "Guides: Embassy.MediaId",
            "Guides: OfficialNotice.Attachments.MediaId",
            "Jobs: Resume.MediaId"),

        new("no code sets it yet",
            "Community: CommunityPost.Attachments.LinkImageMediaId",
            "CommunityProgramme: Community.LogoMediaId",
            "Creator: AcademyCourse.CoverImageUrl",
            "Financial: ContributionFund.MediaReference",
            "Jobs: CandidateProfile.Certifications.MediaId",
            "Jobs: CandidateProfile.Portfolio.MediaId",
            "Location: Country.LandmarkImageUrl",
            "Notifications: Notification.Content.ImageMediaId",
            "Providers: Provider.Certifications.EvidenceMediaId",
            "Providers: Provider.Services.ImageMediaId"),

        new("a copy of a picture on something else, which holds the file",
            "Conversations: Conversation.Context.EntityImageMediaId",
            "Creator: CreatorProfile.AvatarUrl",
            "Financial: DonationCause.MediaReference",
            "Recommendations: RecommendationCandidate.MediaReference"),

        new("an address somewhere else on the web, not an upload",
            "Community: CommunityPost.Attachments.LinkUrl",
            "Community: ContentReport.EvidenceUrl",
            "Integrations: IntegrationConnection.AvatarUrl"),

        new("the identifier of the row itself, not of a file",
            "Conversations: ConversationMessage.Attachment.AttachmentId",
            "Creator: CreatorVerificationApplication.Evidence.EvidenceId",
            "Jobs: JobApplication.Attachments.AttachmentId"),

        new("the name of the terms a member agreed to",
            "Domain: MemberAgreement.Document"),
    ];

    private static readonly IReadOnlyList<string> Listed =
        [.. Claimed.SelectMany(claimer => claimer.Fields), .. NotClaimed.SelectMany(exemption => exemption.Fields)];

    /// <summary>What a class calls or sends to claim a file.</summary>
    private static readonly string[] WaysToClaim =
    [
        nameof(IFileClaims.ClaimWithRowAsync),
        nameof(IMediaAttachments.AttachAsync),
        nameof(IMediaAttachments.PublishProfileImageAsync),
        nameof(PublishProfileImageCommand),
        nameof(IReviewFileKeeper.KeepAsync),
    ];

    /// <summary>What a field for a file is called.</summary>
    private static readonly HashSet<string> FileWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "media", "file", "files", "upload", "uploads", "asset", "assets", "storage", "image", "images", "photo", "photos",
        "picture", "pictures", "video", "videos", "avatar", "logo", "banner", "cover", "gallery", "thumbnail", "selfie",
        "attachment", "attachments", "document", "documents", "evidence",
    };

    /// <summary>What a field that names something ends with. It names a file when a file word comes before it.</summary>
    private static readonly HashSet<string> NamingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "ids", "key", "keys", "reference", "references", "url", "urls", "uri", "uris", "path", "paths",
    };

    [Fact]
    public void Every_stored_field_that_names_a_file_is_claimed_or_says_why_not()
    {
        ShouldBeNone(
            FieldsThatNameAFile().Except(Listed, StringComparer.Ordinal),
            "Media deletes an upload that nothing has claimed after 48 hours. Claim the file in the save that stores it " +
            "and add the field to Claimed, or say in NotClaimed why nothing claims it");
    }

    /// <summary>Also what shows that the search finds anything: with an empty model the test above would pass.</summary>
    [Fact]
    public void Every_field_listed_here_is_stored_and_listed_once()
    {
        ShouldBeNone(
            Listed.Except(FieldsThatNameAFile(), StringComparer.Ordinal),
            "a line for a field that is gone, or has another name now, describes nothing");

        Listed.Should().OnlyHaveUniqueItems("a file is either claimed or it is not");
    }

    [Fact]
    public void Every_class_said_to_claim_files_does_and_is_used()
    {
        var claimers = Claimed.Select(claimer => claimer.By).ToHashSet(StringComparer.Ordinal);
        var claiming = new HashSet<string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);

        foreach (var name in SourceTree.ProductionFiles
                     .SelectMany(file => file.Root.DescendantNodes().OfType<SimpleNameSyntax>()))
        {
            var word = name.Identifier.ValueText;

            if (WaysToClaim.Contains(word, StringComparer.Ordinal))
            {
                claiming.Add(ClassAround(name));
            }
            else if (claimers.Contains(word)
                     && ClassAround(name) is var user
                     && user != word
                     && !user.EndsWith("Module", StringComparison.Ordinal))
            {
                used.Add(word);
            }
        }

        ShouldBeNone(
            claimers.Except(claiming, StringComparer.Ordinal),
            $"a class claims a file with one of these: {string.Join(", ", WaysToClaim)}");

        // A controller is called by its routes.
        ShouldBeNone(
            claimers.Where(claimer => !claimer.EndsWith("Controller", StringComparison.Ordinal))
                .Except(used, StringComparer.Ordinal),
            "a claimer that is registered and never called keeps nothing");
    }

    /// <summary>Names every one of them when it fails.</summary>
    private static void ShouldBeNone(IEnumerable<string> names, string because) =>
        string.Join(", ", names).Should().BeEmpty(because);

    private static string ClassAround(SyntaxNode node) =>
        node.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? string.Empty;

    /// <summary>Without Media, whose own tables are where a claim is kept.</summary>
    private static List<string> FieldsThatNameAFile() =>
    [
        .. from entity in PlatformModel.Value.GetEntityTypes()
           let path = PathTo(entity)
           where !path.StartsWith("Media: ", StringComparison.Ordinal)
           from property in entity.GetDeclaredProperties()
           where NamesAFile(property, path)
           select $"{path}.{property.Name}"
    ];

    /// <summary>The module, the entity, and the way from it to what it owns.</summary>
    private static string PathTo(IEntityType entity) =>
        entity.FindOwnership() is { } ownership
            ? $"{PathTo(ownership.PrincipalEntityType)}.{ownership.PrincipalToDependent!.Name}"
            : $"{entity.ClrType.Assembly.GetName().Name!.Split('.')[^1]}: {entity.ClrType.Name}";

    private static bool NamesAFile(IProperty property, string path)
    {
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;

        if (type == typeof(MediaId))
        {
            return true;
        }

        // A number, a date, a flag or a choice names nothing. A key of a row, its own or another's, names that row.
        if ((type.IsValueType && type != typeof(Guid)) || property.Name is "Id" || property.IsForeignKey())
        {
            return false;
        }

        var words = WordsOf(property.Name);

        return FileWords.Contains(words[^1])
            || (NamingWords.Contains(words[^1]) && words.Concat(WordsOf(path)).Any(FileWords.Contains));
    }

    private static List<string> WordsOf(string name) => [.. Word().Matches(name).Select(word => word.Value)];

    [GeneratedRegex("[A-Z]?[a-z]+|[A-Z]+(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
