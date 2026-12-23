using Diaspora.Contracts.Media.V1;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>One upload is written down in one way, so that what names it can be found by it (23 Dec 2026).</summary>
public sealed class MediaFileReferenceTests
{
    private const string Upload = "0f8fad5b-d9cb-469f-a165-70867728950e";

    [Theory]
    [InlineData("media:" + Upload)]
    [InlineData(Upload)]
    [InlineData("  MEDIA:0F8FAD5B-D9CB-469F-A165-70867728950E ")]
    [InlineData("media:0f8fad5bd9cb469fa16570867728950e")]
    public void However_it_is_spelled_it_names_the_same_upload(string reference)
    {
        MediaFileReference.Read(reference).Should().Be(Guid.Parse(Upload));
        MediaFileReference.Canonical(reference).Should().Be("media:" + Upload);
    }

    [Theory]
    [InlineData("additional_supporting_docs.pdf")]
    [InlineData("media:")]
    [InlineData("media:00000000-0000-0000-0000-000000000000")]
    [InlineData("trust/2026/08/passport.jpg")]
    [InlineData("")]
    public void Other_text_names_no_upload_and_stays_as_it_is(string text)
    {
        MediaFileReference.Read(text).Should().BeNull();
        MediaFileReference.Canonical(text).Should().Be(text);
    }

    [Fact]
    public void Nothing_names_no_upload() => MediaFileReference.Read(null).Should().BeNull();
}
