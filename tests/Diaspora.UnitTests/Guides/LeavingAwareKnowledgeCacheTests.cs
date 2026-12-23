using Diaspora.Modules.Guides.Infrastructure.Knowledge;
using Diaspora.Modules.Guides.Options;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Guides;

/// <summary>
/// The pages about a country are put together once and kept for minutes. One that was put together before an
/// author asked for their account to be deleted still shows their guides, so it is not served from then on, and
/// one put together while they waited is not served once they are back (23 Dec 2026).
/// </summary>
public sealed class LeavingAwareKnowledgeCacheTests
{
    private const string Key = "knowledge:v1:SC:en";

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryKnowledgeCache _kept = new(
        Microsoft.Extensions.Options.Options.Create(new KnowledgeOptions()), new FakeClock(Now));

    [Fact]
    public async Task A_page_is_served_only_while_the_same_members_are_leaving()
    {
        var first = UserId.New();
        var second = UserId.New();

        await With().SetAsync(Key, "with everybody");
        (await With().GetAsync<string>(Key)).Should().Be("with everybody");

        (await With(first).GetAsync<string>(Key)).Should().BeNull("it shows somebody who has asked since");
        await With(first).SetAsync(Key, "without one");

        (await With(first, second).GetAsync<string>(Key)).Should().BeNull("another one has asked since");
        await With(first, second).SetAsync(Key, "without two");

        (await With(second, first).GetAsync<string>(Key)).Should().Be("without two", "in whatever order they are read");
        (await With(first).GetAsync<string>(Key)).Should().Be("without one", "the other one signed in");
        (await With().GetAsync<string>(Key)).Should().Be("with everybody", "both of them did");
    }

    /// <summary>With nobody waiting the pages are where every machine and every older version keeps them.</summary>
    [Fact]
    public async Task With_nobody_leaving_the_key_is_the_one_it_always_was()
    {
        await With().SetAsync(Key, "a page");

        (await _kept.GetAsync<string>(Key)).Should().Be("a page");
    }

    [Fact]
    public async Task What_drops_a_page_drops_it_whoever_is_leaving()
    {
        var leaving = UserId.New();

        await With().SetAsync(Key, "with everybody");
        await With(leaving).SetAsync(Key, "without one");

        await With().InvalidateAsync("knowledge:v1:SC");

        (await With().GetAsync<string>(Key)).Should().BeNull();
        (await With(leaving).GetAsync<string>(Key)).Should().BeNull();
    }

    private LeavingAwareKnowledgeCache With(params UserId[] leaving) => new(_kept, new FakeLeavingMembers(leaving));
}
