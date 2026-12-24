using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Application.Services;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Errors;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Community;

/// <summary>
/// Whom something is open to, when another module holds it (24 Dec 2026). What each module answers is asked over HTTP,
/// in <c>PageEngagementTests</c>.
/// </summary>
public sealed class ContentReferenceResolverTests
{
    private static readonly ContentReference Supper = ContentReference.Create(CommunityContentType.Event, Guid.NewGuid());

    /// <summary>The next module that forgets to say who may open its pages does not open them to everybody.</summary>
    [Fact]
    public async Task What_no_module_answers_for_is_open_to_nobody()
    {
        var events = Holding(Supper, Substitute.For<ICommunityContentSource>());

        (await References(events).DescribeAsync(Supper)).Should().NotBeNull("it can be reported");
        (await References(events).CanReadAsync(Supper)).Should().BeFalse();
        (await References(events).RequireOpenAsync(Supper)).Error.Should().Be(CommunityErrors.ContentNotFound);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Its_module_says_who_reads_it_and_who_does_more_than_that(bool reads, bool acts)
    {
        var events = Holding(Supper, Substitute.For<IReadableContentSource>());
        events.CanReadAsync(Supper.Id, Arg.Any<CancellationToken>()).Returns(reads);
        events.CanActOnAsync(Supper.Id, Arg.Any<CancellationToken>()).Returns(acts);

        (await References(events).CanReadAsync(Supper)).Should().Be(reads);
        (await References(events).RequireOpenAsync(Supper)).IsSuccess.Should().Be(acts);
    }

    /// <summary>Its page can still open, for whoever put it up. Nobody does anything about it any more.</summary>
    [Fact]
    public async Task What_is_gone_answers_like_something_that_was_never_there()
    {
        var events = Holding(Supper, Substitute.For<IReadableContentSource>(), exists: false);
        events.CanActOnAsync(Supper.Id, Arg.Any<CancellationToken>()).Returns(true);

        (await References(events).RequireOpenAsync(Supper)).Error.Should().Be(CommunityErrors.ContentNotFound);
    }

    private static TSource Holding<TSource>(ContentReference content, TSource source, bool exists = true)
        where TSource : class, ICommunityContentSource
    {
        source.ContentType.Returns(content.Type);
        source.DescribeAsync(content.Id, Arg.Any<CancellationToken>()).Returns(new ContentDescriptor
        {
            Reference = content,
            AuthorId = Guid.NewGuid(),
            Title = "Supper by the harbour",
            Exists = exists
        });

        return source;
    }

    private static ContentReferenceResolver References(ICommunityContentSource source)
    {
        var leaving = new FakeLeavingMembers();

        return new ContentReferenceResolver(
            new CommunityContentSourceRegistry([source]),
            Substitute.For<ICommunityPostReader>(),
            Substitute.For<ICommentRepository>(),
            CommunityMediaPolicyTests.Visibility(Substitute.For<ICurrentUser>(), leaving),
            leaving);
    }
}
