using Diaspora.Modules.Notifications.Domain.Events;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>Whether a member wants news by email, and when and where they last said so (23 Dec 2026).</summary>
public sealed class MarketingChoiceTests
{
    private const string SignUp = NotificationPreference.MarketingPlaces.SignUp;
    private const string Settings = NotificationPreference.MarketingPlaces.Settings;

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly NotificationPreference _settings =
        NotificationPreference.CreateDefault(NotificationPreferenceId.New(), UserId.New(), Now);

    [Fact]
    public void It_is_off_until_the_member_says_yes_and_nothing_says_they_chose_that()
    {
        _settings.AllowsMarketing.Should().BeFalse();
        _settings.MarketingChosenAt.Should().BeNull();
        _settings.MarketingChosenIn.Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_first_answer_is_kept_with_when_and_where(bool answer)
    {
        _settings.SetMarketing(answer, SignUp, Now);

        Held().Should().Be((answer, Now, SignUp));
        Announced().Should().Equal(["Marketing"], "that it changed is announced, and never which way");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_same_answer_again_keeps_the_date_of_the_first(bool answer)
    {
        _settings.SetMarketing(answer, SignUp, Now);
        var revision = _settings.Revision;

        _settings.SetMarketing(answer, Settings, Now.AddDays(3));

        Held().Should().Be((answer, Now, SignUp));
        _settings.Revision.Should().Be(revision);
        Announced().Should().HaveCount(1);
    }

    [Fact]
    public void Another_answer_takes_its_place()
    {
        _settings.SetMarketing(true, SignUp, Now);
        _settings.SetMarketing(false, Settings, Now.AddDays(3));

        Held().Should().Be((false, Now.AddDays(3), Settings));
    }

    private (bool, DateTimeOffset?, string?) Held() =>
        (_settings.AllowsMarketing, _settings.MarketingChosenAt, _settings.MarketingChosenIn);

    private IEnumerable<string> Announced() =>
        _settings.DomainEvents.OfType<NotificationPreferenceChangedDomainEvent>().Select(change => change.Section);
}
