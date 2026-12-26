using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// What becomes of a reminder that a member set, when the thing it is about is moved, goes away or comes back —
/// 24 Dec 2026.
/// </summary>
public sealed class SubjectReminderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = Now.AddDays(3);

    [Fact]
    public void One_whose_subject_went_away_is_set_again_when_that_comes_back()
    {
        var reminder = AnHourBefore();

        reminder.LoseSubject().Should().BeTrue();
        reminder.Should().BeEquivalentTo(new
        {
            State = AutomationReminderState.Cancelled,
            ScheduledFor = (DateTimeOffset?)null,
            HasLostSubject = true,
            IsOpen = true
        });

        reminder.GoBy(Start, Now).Should().BeTrue("it comes back for the same date too");
        reminder.Should().BeEquivalentTo(Waiting(Start));
    }

    [Fact]
    public void One_whose_date_came_too_near_is_set_again_when_that_is_put_off()
    {
        var reminder = AnHourBefore();

        reminder.GoBy(Now.AddMinutes(60), Now).Should().BeTrue();
        reminder.Should().BeEquivalentTo(new
        {
            State = AutomationReminderState.Cancelled,
            ScheduledFor = (DateTimeOffset?)null,
            HasLostSubject = false,
            IsOpen = true
        });

        reminder.GoBy(Now.AddMinutes(61), Now).Should().BeTrue();
        reminder.Should().BeEquivalentTo(Waiting(Now.AddMinutes(61)));
    }

    /// <summary>It is due and waits for the sweep. An edit of the title must not take it back.</summary>
    [Fact]
    public void One_that_is_due_is_left_alone_while_its_date_stays()
    {
        var reminder = AnHourBefore();

        reminder.GoBy(Start, Start.AddMinutes(-59)).Should().BeFalse();
        reminder.Should().BeEquivalentTo(Waiting(Start));
    }

    /// <summary>
    /// A member who cancels one means it, whatever had become of it by then. One that failed to go out once has a
    /// reason on it already, and that is not one of the platform's.
    /// </summary>
    [Theory]
    [InlineData("it waits")]
    [InlineData("it failed once")]
    [InlineData("its subject went away")]
    [InlineData("its date came too near")]
    public void One_that_its_member_cancels_stays_cancelled(string after)
    {
        var reminder = AnHourBefore();

        switch (after)
        {
            case "it failed once":
                reminder.MarkFailed("The platform could not send this reminder.");
                break;
            case "its subject went away":
                reminder.LoseSubject();
                break;
            case "its date came too near":
                reminder.GoBy(Now, Now);
                break;
        }

        reminder.Cancel();

        ShouldBeOver(reminder, AutomationReminderState.Cancelled);
    }

    /// <summary>An offer ends when its listing is sold, and does not come back when that is for sale again.</summary>
    [Fact]
    public void One_about_an_offer_does_not_come_back_with_the_listing()
    {
        var reminder = AnHourBefore(AutomationSubjectKinds.Offer);

        reminder.LoseSubject().Should().BeTrue();

        ShouldBeOver(reminder, AutomationReminderState.Cancelled);
    }

    /// <summary>What was said is not said again, and what was given up is not tried again.</summary>
    [Fact]
    public void One_that_was_sent_or_given_up_is_over()
    {
        var sent = AnHourBefore();
        sent.MarkSent(Now);
        ShouldBeOver(sent, AutomationReminderState.Sent);

        var late = AnHourBefore();
        late.Abandon("The event had already started, so this reminder was not sent.");
        ShouldBeOver(late, AutomationReminderState.Failed);
    }

    /// <summary>Messages can arrive twice.</summary>
    [Fact]
    public void A_repeat_changes_nothing()
    {
        var reminder = AnHourBefore();

        reminder.GoBy(Start.AddDays(1), Now).Should().BeTrue();
        reminder.GoBy(Start.AddDays(1), Now).Should().BeFalse();

        reminder.GoBy(Now, Now).Should().BeTrue();
        reminder.GoBy(Now, Now).Should().BeFalse();

        reminder.LoseSubject().Should().BeTrue();
        reminder.LoseSubject().Should().BeFalse();
    }

    /// <summary>
    /// An event ends too, and an offer that is filed under its listing has a date that the listing knows nothing of.
    /// </summary>
    [Theory]
    [InlineData(AutomationSubjectKinds.Event, "start", 0)]
    [InlineData(AutomationSubjectKinds.Event, "end", 3)]
    [InlineData(AutomationSubjectKinds.Offer, "start", 48)]
    [InlineData(AutomationSubjectKinds.Generic, "start", 48)]
    public void Each_counts_back_from_its_own_date(string kind, string anchor, int hoursAfterStart)
    {
        var reminder = AnHourBefore(kind, anchor, Start.AddHours(48));

        reminder.DateOf(Start, Start.AddHours(3)).Should().Be(Start.AddHours(hoursAfterStart));
    }

    /// <summary>A job closes at one moment, whichever word was sent with the reminder.</summary>
    [Fact]
    public void A_thing_with_one_date_has_no_other() =>
        AnHourBefore(AutomationSubjectKinds.Job, "end").DateOf(Start, null).Should().Be(Start);

    private static void ShouldBeOver(AutomationReminder reminder, AutomationReminderState state)
    {
        var revision = reminder.Revision;

        reminder.IsOpen.Should().BeFalse();
        reminder.LoseSubject().Should().BeFalse();
        reminder.GoBy(Start.AddDays(1), Now).Should().BeFalse();

        reminder.State.Should().Be(state);
        reminder.Revision.Should().Be(revision);
    }

    private static object Waiting(DateTimeOffset moment) => new
    {
        State = AutomationReminderState.Scheduled,
        SubjectMoment = moment,
        ScheduledFor = moment.AddHours(-1),
        FailureReason = (string?)null
    };

    private static AutomationReminder AnHourBefore(
        string kind = AutomationSubjectKinds.Event, string anchor = "start", DateTimeOffset? moment = null)
    {
        var date = moment ?? Start;
        var reminder = AutomationReminder.Configure(
            UserId.New(), kind, Guid.NewGuid(), "Harvest supper", date, 60, anchor, "UTC", Now);

        reminder.MarkScheduled(date.AddHours(-1));
        return reminder;
    }
}
