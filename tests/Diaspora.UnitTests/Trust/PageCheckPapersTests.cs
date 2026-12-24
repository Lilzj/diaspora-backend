using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Extensibility.Handlers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// Which papers prove a home, and which an item on sale — 24 Dec 2026. Every kind of document is asked about, so one
/// that is added later proves neither until somebody says so.
/// </summary>
public sealed class PageCheckPapersTests
{
    private static readonly HousingListingVerificationHandler Home = new();

    private static readonly MarketplaceListingVerificationHandler Item = new();

    [Fact]
    public void Three_papers_each_prove_a_home() =>
        EnoughAlone(Home).Should().BeEquivalentTo(
        [
            VerificationDocumentType.TitleDeed,
            VerificationDocumentType.AgreementAllowingLetting,
            VerificationDocumentType.OwnerOnlyTaxBill
        ]);

    /// <summary>A photo of the serial number is another kind. The platform's owner said it is never enough alone.</summary>
    [Fact]
    public void One_kind_of_paper_proves_an_item() =>
        EnoughAlone(Item).Should().Equal(VerificationDocumentType.ProofOfOwnership);

    /// <summary>A passport beside a deed would be a personal paper that nobody needs to read.</summary>
    [Fact]
    public void Only_a_utility_bill_can_be_added_to_what_proves_a_home() =>
        CanBeAdded(Home, VerificationDocumentType.TitleDeed).Should().Equal(VerificationDocumentType.UtilityBill);

    [Fact]
    public void Only_a_photo_of_the_serial_number_can_be_added_to_what_proves_an_item() =>
        CanBeAdded(Item, VerificationDocumentType.ProofOfOwnership)
            .Should().Equal(VerificationDocumentType.SerialNumberPhoto);

    [Fact]
    public void A_refusal_says_what_would_prove_it()
    {
        PageVerificationHandler[] kinds = [Home, Item];

        foreach (var kind in kinds)
        {
            Refusals(kind).Should().ContainSingle().Which.Should().EndWith(kind.WhatProvesIt);
        }
    }

    private static IEnumerable<VerificationDocumentType> EnoughAlone(PageVerificationHandler kind) =>
        Enum.GetValues<VerificationDocumentType>().Where(paper => Refusals(kind, paper).Count == 0);

    /// <summary>The papers that are taken beside one that proves it, and would not do alone.</summary>
    private static IEnumerable<VerificationDocumentType> CanBeAdded(
        PageVerificationHandler kind, VerificationDocumentType proof) =>
        Enum.GetValues<VerificationDocumentType>()
            .Except(EnoughAlone(kind))
            .Where(paper => Refusals(kind, proof, paper).Count == 0);

    private static IReadOnlyCollection<string> Refusals(
        PageVerificationHandler kind, params VerificationDocumentType[] papers)
    {
        var now = DateTimeOffset.UtcNow;
        var check = VerificationRequest.Open(UserId.From(Guid.NewGuid()), kind.Type, now);

        foreach (var paper in papers)
        {
            check.AttachDocument(paper, $"storage/{paper}", now);
        }

        return kind.Validate(check);
    }
}
