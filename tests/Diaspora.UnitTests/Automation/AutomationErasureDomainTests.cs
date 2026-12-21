using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Scheduling;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// The one change an erasure makes to what a member shares with others in Automation — 21 Dec 2026.
/// <para>
/// A shared reminder loses the member's identifiers — and is called off when nobody is left in it,
/// because an empty audience is the one that means everybody. (A community's automation is not changed
/// at all: its history captured the community's name, not the member's.)
/// </para>
/// </summary>
public sealed class AutomationErasureDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    // ── A shared reminder's audience ────────────────────────────────────────────────────────

    [Fact]
    public void Forgetting_an_owner_keeps_the_others_and_the_reminder()
    {
        var member = Guid.NewGuid();
        var other = Guid.NewGuid();

        var horizon = Horizon(member, other);

        horizon.ForgetOwners([member], "Nobody left.", Now).Should().BeTrue();

        horizon.Owners().Should().Equal(other);
        horizon.Status.Should().Be(AutomationOccurrenceStatus.Pending);

        horizon.ForgetOwners([member], "Nobody left.", Now).Should().BeFalse("a second run changes nothing");
    }

    [Fact]
    public void Forgetting_the_last_owner_calls_the_reminder_off_rather_than_leaving_it_to_everybody()
    {
        var member = Guid.NewGuid();
        var creatorRecord = Guid.NewGuid();

        var horizon = Horizon(member, creatorRecord);

        horizon.ForgetOwners([member, creatorRecord], "Nobody left.", Now).Should().BeTrue();

        horizon.Owners().Should().BeEmpty();
        horizon.Status.Should().Be(AutomationOccurrenceStatus.Cancelled,
            "an empty audience means anybody watching, which this never was");
        horizon.Resolution.Should().Be("Nobody left.");
    }

    [Fact]
    public void A_reminder_for_anybody_watching_is_not_touched()
    {
        var horizon = Horizon();

        horizon.ForgetOwners([Guid.NewGuid()], "Nobody left.", Now).Should().BeFalse();

        horizon.Owners().Should().BeEmpty();
        horizon.Status.Should().Be(AutomationOccurrenceStatus.Pending, "a public subject's reminder stays armed");
    }

    private static AutomationSubjectHorizon Horizon(params Guid[] owners) =>
        AutomationSubjectHorizon.Schedule(
            "listing.expiring", "listing", Guid.NewGuid(), "A listing", Now.AddDays(5), Now.AddDays(4), "UTC",
            owners, "{}", "It is about to stop being shown.", Now);
}
