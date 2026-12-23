using System.Net;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What becomes of the files a member sends to be checked, 23 Dec 2026.
/// <para>
/// Media deletes the file of every upload nothing has claimed after two days. Trust named the files of a check and
/// never claimed them, so a check that waited longer than that for a reviewer reached them without its documents.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class ReviewEvidenceTests : TrustOutcomeTestBase
{
    private const string Verifications = "/api/v1/trust/verifications";

    public ReviewEvidenceTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_document_sent_for_review_is_still_there_for_the_reviewer_two_days_later()
    {
        var member = await NewcomerAsync();
        var document = await member.Client.UploadIdentityPhotoAsync();
        var selfie = await member.Client.UploadIdentityPhotoAsync();

        var check = await AskAsync(member, $"{Verifications}/identity", new
        {
            documentType = "Passport",
            issueCountry = "NG",
            documentReference = $"media:{document}",
            selfieReference = $"media:{selfie}"
        });

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, document, selfie);

        (await Factory.IsKeptAsync(document)).Should().BeTrue("nobody has looked at the document yet");
        (await Factory.IsKeptAsync(selfie)).Should().BeTrue("a reviewer compares the document with the selfie");

        var reviewer = await StaffAsync();
        var opened = await IdentityApiClient.ReadDataAsync<Opened>(
            await reviewer.Client.GetAsync($"{Verifications}/{check}"));

        await CanBeReadAsync(reviewer, opened.Documents.Should().ContainSingle().Which.DocumentUrl);
        await CanBeReadAsync(reviewer, opened.SelfieUrl);
    }

    private static async Task CanBeReadAsync(Person reader, string? link)
    {
        link.Should().NotBeNull("the reviewer is given a link to every file that came with the check");

        var read = await reader.Client.GetAsync(link);

        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await read.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();
    }

    private sealed record Opened(IReadOnlyList<OpenedDocument> Documents, string? SelfieUrl);

    private sealed record OpenedDocument(string? DocumentUrl);
}
