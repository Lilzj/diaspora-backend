using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>The order of a collection, given by somebody who may not be shown all of it (24 Dec 2026).</summary>
public sealed class MediaCollectionTests
{
    private static readonly MediaId A = MediaId.New();
    private static readonly MediaId B = MediaId.New();
    private static readonly MediaId C = MediaId.New();
    private static readonly MediaId Hidden = MediaId.New();
    private static readonly MediaId Elsewhere = MediaId.New();

    [Fact]
    public void An_order_names_each_file_that_somebody_is_shown_and_once()
    {
        MediaId[][] refused = [[], [A, B], [A, B, B], [A, B, C, C], [A, B, Elsewhere], [A, B, C, Elsewhere]];

        foreach (var order in refused)
        {
            var collection = Holding(A, Hidden, B, C);

            collection.Reorder(order, shown: [A, B, C]).Error.Should().Be(MediaErrors.CollectionItemNotFound);
            Order(collection).Should().Equal(A, Hidden, B, C);
        }
    }

    [Fact]
    public void What_somebody_is_not_shown_keeps_its_place()
    {
        foreach (var (before, after) in new[]
                 {
                     (new[] { Hidden, A, B, C }, new[] { Hidden, C, A, B }),
                     ([A, Hidden, B, C], [C, Hidden, A, B]),
                     ([A, B, C, Hidden], [C, A, B, Hidden])
                 })
        {
            var collection = Holding(before);

            collection.Reorder([C, A, B], shown: [A, B, C]).IsSuccess.Should().BeTrue();
            Order(collection).Should().Equal(after);
            collection.OrderedItems.Select(item => item.Position).Should().Equal(0, 1, 2, 3);
        }
    }

    /// <summary>A list from before a file was withheld still names it, and says where it goes.</summary>
    [Fact]
    public void An_order_may_name_what_somebody_is_no_longer_shown()
    {
        var collection = Holding(A, Hidden, B, C);

        collection.Reorder([C, B, Hidden, A], shown: [A, B, C]).IsSuccess.Should().BeTrue();

        Order(collection).Should().Equal(C, B, Hidden, A);
    }

    private static MediaCollection Holding(params MediaId[] files)
    {
        var collection = MediaCollection.Create(
            MediaCollectionKind.Gallery, MediaOwner.Create(MediaOwnerType.Provider, Guid.NewGuid()), UserId.New()).Value;

        foreach (var file in files)
        {
            collection.Add(file).IsSuccess.Should().BeTrue();
        }

        return collection;
    }

    private static IEnumerable<MediaId> Order(MediaCollection collection) =>
        collection.OrderedItems.Select(item => item.MediaId);
}
