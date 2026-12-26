using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Automation.Application.Consumers;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.Automation.Options;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// What people are told of a day before, when the thing it is about is edited — 24 Dec 2026.
/// </summary>
public sealed class SubjectHorizonServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Host = Guid.NewGuid();

    private readonly FakeClock _clock = new(Now);
    private readonly IErasedMemberCheck _erased = Substitute.For<IErasedMemberCheck>();

    private readonly IAutomationSubjectHorizonRepository _horizons =
        Substitute.For<IAutomationSubjectHorizonRepository>();

    /// <summary>
    /// The sweep comes by every two minutes, so what fell due can still be waiting, or be going out just now.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_edit_that_leaves_the_date_alone_does_not_take_back_what_is_due(bool isGoingOut)
    {
        var horizon = Remembered();
        _clock.Set(horizon.DueAt.AddMinutes(1));

        if (isGoingOut)
        {
            horizon.TryClaim("the sweep", _clock.UtcNow, TimeSpan.FromMinutes(5)).Should().BeTrue();
        }

        (await ArmAsync(horizon, horizon.SubjectMoment, title: "Renamed")).Should().BeTrue();

        horizon.Should().BeEquivalentTo(new
        {
            Status = AutomationOccurrenceStatus.Pending,
            DueAt = _clock.UtcNow.AddMinutes(-1),
            SubjectTitle = "Renamed"
        });
    }

    /// <summary>What a member set for themself waits for the same sweep.</summary>
    [Fact]
    public async Task An_edit_that_leaves_the_date_alone_does_not_take_back_a_members_own_reminder()
    {
        var (jobId, closesAt) = (Guid.NewGuid(), Now.AddMinutes(59));
        var reminder = AutomationReminder.Configure(
            UserId.New(), AutomationSubjectKinds.Job, jobId, "Kitchen help", closesAt, 60, "start", "UTC", Now);
        reminder.MarkScheduled(closesAt.AddHours(-1));
        var reminders = Substitute.For<IAutomationReminderRepository>();
        reminders.ListOpenBySubjectAsync(jobId, Arg.Any<CancellationToken>()).Returns([reminder]);

        await new JobUpdatedHorizonConsumer(Service(), reminders, _clock).Handle(
            new IntegrationEventNotification<JobUpdatedIntegrationEvent>(new JobUpdatedIntegrationEvent
            {
                JobId = jobId,
                EmployerId = Guid.NewGuid(),
                ChangedFields = ["description"],
                ChangedAt = Now,
                IsListedPublicly = true,
                Title = "Kitchen help",
                ClosingAt = closesAt,
                IsOpen = true
            }),
            CancellationToken.None);

        reminder.Should().BeEquivalentTo(new
        {
            State = AutomationReminderState.Scheduled,
            ScheduledFor = Now.AddMinutes(-1)
        });
    }

    /// <summary>However little it was brought forward: there is no day left to tell people in.</summary>
    [Fact]
    public async Task A_date_that_is_brought_forward_too_far_is_not_told()
    {
        var horizon = Remembered();
        _clock.Set(horizon.DueAt.AddMinutes(1));

        (await ArmAsync(horizon, horizon.SubjectMoment.AddMinutes(-30))).Should().BeFalse();

        horizon.Status.Should().Be(AutomationOccurrenceStatus.Skipped);
    }

    [Fact]
    public async Task A_date_that_moves_is_told_to_the_people_it_is_for_now()
    {
        var horizon = Remembered();
        horizon.Owners().Should().BeEmpty();

        (await ArmAsync(horizon, Now.AddDays(5), owners: [Host])).Should().BeTrue();

        horizon.SubjectMoment.Should().Be(Now.AddDays(5));
        horizon.Owners().Should().Equal(Host);
    }

    /// <summary>No owners means everybody, so that must not be what is left when the last of them is erased.</summary>
    [Fact]
    public async Task A_date_that_is_for_erased_members_only_is_told_to_nobody()
    {
        var horizon = Remembered();
        _erased.IsErasedAsync(Host, Arg.Any<CancellationToken>()).Returns(true);

        (await ArmAsync(horizon, Now.AddDays(5), owners: [Host])).Should().BeFalse();

        horizon.Status.Should().Be(AutomationOccurrenceStatus.Cancelled);
    }

    /// <summary>
    /// An event that was called off can still be edited, and nobody is to hear that it starts soon. When it is
    /// published again, they are.
    /// </summary>
    [Fact]
    public async Task What_went_away_is_told_again_when_it_is_there_again_and_not_when_it_is_edited()
    {
        var horizon = Remembered();
        horizon.Cancel("The event was cancelled.", Now);

        (await ArmAsync(horizon, Now.AddDays(5))).Should().BeFalse();
        horizon.Status.Should().Be(AutomationOccurrenceStatus.Cancelled);

        (await ArmAsync(horizon, Now.AddDays(5), bringBack: true)).Should().BeTrue();
        horizon.Should().BeEquivalentTo(new
        {
            Status = AutomationOccurrenceStatus.Pending,
            SubjectMoment = Now.AddDays(5),
            Resolution = (string?)null,
            CompletedAt = (DateTimeOffset?)null
        });
    }

    /// <summary>It is there again, though its date leaves no time to tell people. An edit can put that off.</summary>
    [Fact]
    public async Task What_comes_back_too_near_waits_for_another_date()
    {
        var horizon = Remembered();
        horizon.Cancel("The event is no longer shown.", Now);

        (await ArmAsync(horizon, Now.AddHours(2), bringBack: true)).Should().BeFalse();
        horizon.Status.Should().Be(AutomationOccurrenceStatus.Skipped);
        await _horizons.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());

        (await ArmAsync(horizon, Now.AddDays(5))).Should().BeTrue();
        horizon.Status.Should().Be(AutomationOccurrenceStatus.Pending);
    }

    /// <summary>People have heard of it once, and that is enough.</summary>
    [Fact]
    public async Task What_was_told_is_not_told_again_when_the_thing_comes_back()
    {
        var horizon = Remembered();
        horizon.Complete(Now);
        horizon.Cancel("The event is no longer shown.", Now);

        (await ArmAsync(horizon, Now.AddDays(5), bringBack: true)).Should().BeFalse();

        horizon.Status.Should().Be(AutomationOccurrenceStatus.Completed);
    }

    /// <summary>An event in three days that everybody can find.</summary>
    private AutomationSubjectHorizon Remembered()
    {
        var startsAt = Now.AddDays(3);

        var horizon = AutomationSubjectHorizon.Schedule(
            "event.startingSoon", AutomationSubjectKinds.Event, Guid.NewGuid(), "Harvest supper",
            startsAt, startsAt.AddDays(-1), "UTC", [], "{}", "It is starting soon.", Now);

        _horizons
            .FindAsync(horizon.TriggerKey, horizon.SubjectId, Arg.Any<CancellationToken>())
            .Returns(horizon);

        return horizon;
    }

    private Task<bool> ArmAsync(
        AutomationSubjectHorizon horizon,
        DateTimeOffset startsAt,
        string title = "Harvest supper",
        IReadOnlyList<Guid>? owners = null,
        bool bringBack = false) =>
        Service().ArmAsync(
            horizon.TriggerKey,
            horizon.SubjectKind,
            horizon.SubjectId,
            title,
            startsAt,
            null,
            owners ?? [],
            new Dictionary<string, string?>(),
            "It is starting soon.",
            bringBack);

    private AutomationSubjectHorizonService Service() => new(
        _horizons,
        _erased,
        _clock,
        Options.Create(new AutomationOptions()),
        NullLogger<AutomationSubjectHorizonService>.Instance);
}
