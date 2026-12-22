using Diaspora.Modules.Analytics.Application.Ingestion;
using Diaspora.Modules.Analytics.Application.Services;
using Diaspora.Modules.Analytics.Domain.Dimensions;
using Diaspora.Modules.Analytics.Domain.Enums;
using Diaspora.Modules.Analytics.Domain.Identifiers;
using Diaspora.Modules.Analytics.Domain.Repositories;
using Diaspora.Modules.Analytics.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Analytics;

/// <summary>
/// Who may read the figures of something that changed hands without being published again.
/// </summary>
public sealed class AnalyticsContentOwnerTests
{
    private static readonly DateTimeOffset Published = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Content = Guid.NewGuid();
    private static readonly Guid Before = Guid.NewGuid();
    private static readonly Guid After = Guid.NewGuid();

    private readonly IAnalyticsContentDimensionRepository _dimensions =
        Substitute.For<IAnalyticsContentDimensionRepository>();

    private readonly FakeErasedMembers _erased = new();

    [Fact]
    public async Task Only_whose_it_is_changes()
    {
        var dimension = AlreadyPublished();

        await HandOnAsync();

        dimension.OwnerUserId.Should().Be(After);
        dimension.Title.Should().Be("An association");
        dimension.PublishedAt.Should().Be(Published);
    }

    [Fact]
    public async Task An_erased_account_is_never_given_it()
    {
        var dimension = AlreadyPublished();

        _erased.Erase(After);

        await HandOnAsync();

        dimension.OwnerUserId.Should().Be(Before);
    }

    [Fact]
    public async Task What_was_never_published_is_not_added()
    {
        await HandOnAsync();

        _dimensions.DidNotReceiveWithAnyArgs().Add(default!);
    }

    private AnalyticsContentDimension AlreadyPublished()
    {
        var dimension = AnalyticsContentDimension.Observe(
            AnalyticsContentDimensionId.New(),
            AnalyticsContentType.Organization,
            Content,
            Before,
            Published,
            title: "An association",
            publishedAt: Published);

        _dimensions
            .FindAsync(AnalyticsContentType.Organization, Content, Arg.Any<CancellationToken>())
            .Returns(dimension);

        return dimension;
    }

    private Task HandOnAsync()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AnalyticsOptions());

        var recorder = new AnalyticsDimensionRecorder(
            _dimensions,
            Substitute.For<IAnalyticsEventHousekeeping>(),
            new AnalyticsReportingCalendar(Substitute.For<IClock>(), options),
            _erased);

        return recorder.ChangeOwnerAsync(AnalyticsContentType.Organization, Content, After);
    }
}
