using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// A receipt that says "deleted when the review ends" or "kept for 12 months, then deleted" makes a promise, and
/// something has to keep it — 23 Dec 2026.
/// <para>
/// The promises were made long before anything kept them, in ordinary lines that nothing could tell from the ones for
/// what stays for good. Since then a line that ends says when, as a type, and an account is gone through again when it
/// does. That only works for lines built by <c>KeptUntil</c>, so the words may not be used in any other.
/// </para>
/// <para>
/// Each rule also names what it found. One that looked in the wrong place would otherwise pass by finding nothing.
/// </para>
/// </summary>
public sealed partial class KeptUntilArchitectureTests
{
    private const string Helper = "KeptUntil";
    private const string HelperPath = "src/Diaspora.Platform/Operations/Privacy/KeptUntil.cs";
    private const string WordsPath = "src/Diaspora.Operations/Privacy/PolicyErasureRetention.cs";

    /// <summary>Every sentence that says how long something is kept, and every name of something under review.</summary>
    private static readonly string[] Promises =
    [
        "CommunityPrivacy.PostsUnderReviewDataSet",
        "CommunityPrivacy.CommentsUnderReviewDataSet",
        "CommunityPrivacy.UnderReviewReason",
        "CommunityLifePrivacy.EventsUnderReviewDataSet",
        "CommunityLifePrivacy.EventsUnderReviewReason",
        "CommunityLifePrivacy.OrganisationsUnderReviewDataSet",
        "CommunityLifePrivacy.OrganisationsUnderReviewReason",
        "FinancialPrivacy.UnderReviewDataSet",
        "FinancialPrivacy.UnderReviewReason",
        "FinancialPrivacy.UnsettledReason",
        "FinancialPrivacy.DestinationsInUseDataSet",
        "FinancialPrivacy.DestinationInUseReason",
        "GuidesPrivacy.GuidesUnderReviewDataSet",
        "GuidesPrivacy.UnderReviewReason",
        "HousingPrivacy.UnderReviewDataSet",
        "HousingPrivacy.UnderReviewReason",
        "JobsPrivacy.UnderReviewDataSet",
        "JobsPrivacy.UnderReviewReason",
        "MarketplacePrivacy.UnderReviewDataSet",
        "MarketplacePrivacy.UnderReviewReason",
        "MediaPrivacy.FilesUnderReviewDataSet",
        "MediaPrivacy.UnderReviewReason",
        "MediaPrivacy.ListingPhotosReason",
        "ProvidersPrivacy.BusinessesUnderReviewDataSet",
        "ProvidersPrivacy.BusinessesUnderReviewReason",
        "TrustPrivacy.CasesStillOpenReason",
        "IdentityPrivacy.UntilSuspensionEndsReason",
    ];

    /// <summary>Every line that ends, by the file that builds it.</summary>
    private static readonly string[] LinesThatEnd =
    [
        "CommunityLifePrivacyProviders.ReviewEnds",
        "CommunityLifePrivacyProviders.ReviewEnds",
        "CommunityPrivacyProviders.ComplaintsPeriodEnds",
        "CommunityPrivacyProviders.ReviewEnds",
        "CommunityPrivacyProviders.ReviewEnds",
        "CommunityProgrammePrivacyProviders.FinancialPeriodEnds",
        "CreatorPrivacyProviders.FinancialPeriodEnds",
        "CreatorPrivacyProviders.FinancialPeriodEnds",
        "FinancialPrivacyProviders.FinancialPeriodEnds",
        "FinancialPrivacyProviders.ReviewEnds",
        "GuidesPrivacyProviders.ReviewEnds",
        "HousingPrivacyProviders.ReviewEnds",
        "IdentityPrivacyProviders.BanEnds",
        "IdentityPrivacyProviders.ComplaintsPeriodEnds",
        "IdentityPrivacyProviders.SecurityActivityPeriodEnds",
        "JobsPrivacyProviders.ReviewEnds",
        "MarketplacePrivacyProviders.ReviewEnds",
        "MediaPrivacyProviders.ReviewEnds",
        "MediaPrivacyProviders.ReviewEnds",
        "ProvidersPrivacyProviders.ReviewEnds",
        "TrustPrivacyProviders.ComplaintsPeriodEnds",
        "TrustPrivacyProviders.ComplaintsPeriodEndsForEverybody",
        "TrustPrivacyProviders.ReviewEnds",
    ];

    [Fact]
    public void How_long_something_is_kept_is_read_in_one_place()
    {
        string[] periods = ["ComplaintsReason", "SecurityActivityReason", "FinancialRecordsReason"];

        var readers = SourceTree.ProductionFiles
            .SelectMany(file => file.Root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(name => periods.Contains(name.Identifier.Text))
                .Select(name => $"{file.Path}: {name.Identifier.Text}"))
            .Order(StringComparer.Ordinal);

        readers.Should().Equal(
        [
            // Written here, from the periods of the platform's policies.
            $"{WordsPath}: ComplaintsReason",
            $"{WordsPath}: FinancialRecordsReason",
            $"{WordsPath}: SecurityActivityReason",

            // And put into a line here.
            $"{HelperPath}: ComplaintsReason",
            $"{HelperPath}: ComplaintsReason",
            $"{HelperPath}: FinancialRecordsReason",
            $"{HelperPath}: SecurityActivityReason",
        ], "a line with these words and without an end is a promise that nothing keeps");
    }

    [Fact]
    public void Only_a_line_that_ends_says_when_something_goes()
    {
        var files = SourceTree.ProductionFiles.Where(IsAboutErasure).ToList();
        var worded = files.SelectMany(PromisesIn).ToList();

        worded.Should().BeEquivalentTo(Promises, "a new one is decided about here, and then built with the helper");

        var uses = files
            .SelectMany(file => file.Root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Where(access => access.Expression is IdentifierNameSyntax && worded.Contains(access.ToString()))
                .Select(access => (
                    Text: access.ToString(), Place: file.Locate(access), Ends: IsInALineThatEnds(access))))
            .ToList();

        uses.Where(use => !use.Ends).Select(use => $"{use.Place} {use.Text}").Should().BeEmpty(
            "the platform goes by the type and not by the words: build this line with KeptUntil");
        uses.Select(use => use.Text).Distinct().Should().BeEquivalentTo(worded, "one that is never said is not a promise");

        // And nobody writes one into the line itself.
        files.SelectMany(file => TextIn(file.Root)
                .Where(text => Promise().IsMatch(text.ValueText)
                    && text.Parent!.FirstAncestorOrSelf<FieldDeclarationSyntax>() is null
                    && !IsInALineThatEnds(text.Parent!))
                .Select(text => $"{file.Locate(text.Parent!)} {text}"))
            .Should().BeEmpty("a sentence like this one belongs into a constant, where this test finds it");
    }

    [Fact]
    public void Every_line_that_ends_is_known_by_name()
    {
        var built = SourceTree.ProductionFiles
            .Where(file => file.Path != HelperPath)
            .SelectMany(file => file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(IsTheHelper)
                .Select(call => ((MemberAccessExpressionSyntax)call.Expression).Name.Identifier.Text)

                // What goes has gone. It ends nothing.
                .Where(method => method != "SafetyRecordsThatGo")
                .Select(method => $"{Path.GetFileNameWithoutExtension(file.Path)}.{method}"))
            .Order(StringComparer.Ordinal);

        built.Should().Equal(LinesThatEnd,
            "somebody who adds one has made a promise, and has to see that the erasure keeps it when it is asked again");
    }

    [Fact]
    public void Nobody_else_says_that_a_line_ends()
    {
        SourceTree.ProductionFiles
            .Where(file => file.Root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(name => name.Identifier.Text == "ErasureRetentionEnd"))
            .Select(file => file.Path)
            .Order(StringComparer.Ordinal)
            .Should().Equal(
                "src/Diaspora.Infrastructure/Identity/Hosting/ErasureFollowUpPass.cs",
                "src/Diaspora.Operations/Privacy/SubjectRightsServices.cs",
                HelperPath,
                "src/Diaspora.Platform/Operations/Privacy/PrivacyContracts.cs");
    }

    /// <summary>Everything that erases, except the two files that the rule above names.</summary>
    private static bool IsAboutErasure(SourceFile file) =>
        file.Path is not (HelperPath or WordsPath)
        && (file.Path.Contains("/Privacy/", StringComparison.Ordinal)
            || file.Path.EndsWith("PrivacyProviders.cs", StringComparison.Ordinal));

    /// <summary>The constants of a file whose words say when something goes, as <c>Type.Name</c>.</summary>
    private static IEnumerable<string> PromisesIn(SourceFile file) =>
        file.Root.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Where(field => field.Parent?.Parent is FieldDeclarationSyntax
                && field.Initializer is { } initializer
                && Promise().IsMatch(string.Concat(TextIn(initializer).Select(text => text.ValueText))))
            .Select(field => $"{field.FirstAncestorOrSelf<TypeDeclarationSyntax>()!.Identifier.Text}.{field.Identifier.Text}");

    /// <summary>Every piece of text, also one with a value put into it.</summary>
    private static IEnumerable<SyntaxToken> TextIn(SyntaxNode node) =>
        node.DescendantTokens().Where(token =>
            token.IsKind(SyntaxKind.StringLiteralToken) || token.IsKind(SyntaxKind.InterpolatedStringTextToken));

    /// <summary>
    /// Whether these words are handed to the helper, directly or through a method that does nothing but call it.
    /// </summary>
    private static bool IsInALineThatEnds(SyntaxNode words) =>
        words.Ancestors().OfType<InvocationExpressionSyntax>()
            .Any(call => IsTheHelper(call)
                || (call.Expression is IdentifierNameSyntax own
                    && words.SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                        .Any(method => method.Identifier.Text == own.Identifier.Text
                            && method.ExpressionBody?.Expression is InvocationExpressionSyntax body
                            && IsTheHelper(body))));

    private static bool IsTheHelper(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax type }
        && type.Identifier.Text == Helper;

    [GeneratedRegex(
        @"under review|pending review|review (ends|is over)|suspension ends|then deleted|until somebody has|on its way to|\d+ (month|year)s",
        RegexOptions.IgnoreCase)]
    private static partial Regex Promise();
}
