using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>What makes a message the same message: the fact, the rule, the person and the subject.</summary>
public sealed class NotificationIdentityTests
{
    private const string Rule = "community.comment";

    private static readonly Guid Fact = Guid.Parse("5b0f7c1e-3a52-4a0e-9d1c-7f2f6f0c8a11");
    private static readonly UserId Reader = UserId.From(Guid.Parse("a8d3b6d4-0c55-4b1b-8f0a-1f6f2f9b7e22"));
    private static readonly NotificationSource Post = About("42");

    /// <summary>
    /// A literal, because a fact can be delivered again after a release. Working the identifier out any
    /// other way would make a stranger of every message already sent, and tell each repeat as news.
    /// </summary>
    [Fact]
    public void One_fact_makes_the_same_message_in_every_release()
    {
        NotificationIdentity.For(Fact, Rule, Reader, Post).Value
            .Should().Be(Guid.Parse("d0eeec11-8680-81ba-9645-155f0f785e0d"));
    }

    [Fact]
    public void Another_fact_rule_person_or_subject_makes_another_message()
    {
        new[]
        {
            NotificationIdentity.For(Fact, Rule, Reader, Post),
            NotificationIdentity.For(Guid.NewGuid(), Rule, Reader, Post),
            NotificationIdentity.For(Fact, "community.reply", Reader, Post),
            NotificationIdentity.For(Fact, Rule, UserId.New(), Post),
            NotificationIdentity.For(Fact, Rule, Reader, About("43"))
        }.Should().OnlyHaveUniqueItems();
    }

    /// <summary>Otherwise every fact without one is the same fact, and only the first is ever told.</summary>
    [Fact]
    public void A_fact_with_no_identifier_is_refused()
    {
        FluentActions.Invoking(() => NotificationIdentity.For(Guid.Empty, Rule, Reader, Post))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    private static NotificationSource About(string post) =>
        NotificationSource.Create("Community", "CommentAdded", "post", post);
}
