using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Community.V1.Follows;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Modules.Notifications.Application.Consumers.Guides;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// A guide's first publication is announced to its author's followers — never on behalf of an erased
/// author (21 Dec 2026).
/// <para>
/// The consumer took "the member port does not know them" to mean "there is nobody to name, so tell
/// nobody". Since the port answers an erased member as "Deleted member", that reading would have told
/// every follower that "Deleted member" published a guide: a message about nobody, sent because the
/// guide's event outlived its author. The same event, for an author who is still here, is announced.
/// </para>
/// </summary>
public sealed class GuideFollowersErasedAuthorTests
{
    private static readonly Guid Author = Guid.Parse("4c1f7a2e-9b3d-4e5f-a6b7-c8d9e0f1a2b3");

    private static readonly Guid Follower = Guid.Parse("9e8d7c6b-5a4f-4e3d-b2c1-a0f9e8d7c6b5");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_erased_authors_followers_are_not_told_about_the_guide(bool erased)
    {
        var author = erased
            ? MemberProfile.Erased(Author)
            : new MemberProfile { UserId = Author, DisplayName = "Amara Okafor" };

        (await AnnouncedAsync(author, FirstPublication())).Should().Be(erased ? 0 : 1);
    }

    /// <summary>
    /// Followers are sent a link to it (23 Dec 2026). Null is a message from before it was said who can find it.
    /// </summary>
    [Theory]
    [InlineData(null, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Followers_are_told_about_a_guide_that_anybody_could_find(bool? isListedPublicly, int told)
    {
        var author = new MemberProfile { UserId = Author, DisplayName = "Amara Okafor" };

        (await AnnouncedAsync(author, FirstPublication() with { IsListedPublicly = isListedPublicly }))
            .Should().Be(told);
    }

    /// <summary>How many of the author's followers, of whom there is one, are told.</summary>
    private static async Task<int> AnnouncedAsync(
        MemberProfile author, GuidePublishedIntegrationEvent publication)
    {
        var dispatcher = Substitute.For<INotificationDispatcher>();
        dispatcher.DispatchAsync(default!, default)
            .ReturnsForAnyArgs(Result.Success(NotificationDispatchResult.Nothing(UserId.From(Follower))));

        var followers = Substitute.For<IMemberFollowerDirectory>();
        followers.ListFollowerPageAsync(Author, Arg.Is(0), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<Guid> { Follower });

        var members = Substitute.For<IMemberProfileService>();
        members.IsAvailable.Returns(true);
        members.ResolveAsync(default!, default)
            .ReturnsForAnyArgs((IReadOnlyDictionary<Guid, MemberProfile>)new Dictionary<Guid, MemberProfile>
            {
                [Author] = author
            });

        var consumer = new GuidePublishedFollowersConsumer(dispatcher, followers, members);

        await consumer.Handle(
            new IntegrationEventNotification<GuidePublishedIntegrationEvent>(publication),
            CancellationToken.None);

        return dispatcher.ReceivedCalls().Count();
    }

    private static GuidePublishedIntegrationEvent FirstPublication() => new()
    {
        GuideId = Guid.NewGuid(),
        Slug = "moving-to-leeds",
        Title = "Moving to Leeds",
        CategoryKey = "relocation",
        Tags = [],
        CountryCode = "GB",
        Language = "en",
        AuthorId = Author,
        Version = 1,
        IsFirstPublication = true,
        PublishedAt = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero)
    };
}
