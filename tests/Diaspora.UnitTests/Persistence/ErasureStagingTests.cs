using Diaspora.Domain.Abstractions;
using Diaspora.Persistence.ChangeTracking;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.UnitTests.Persistence;

/// <summary>
/// One erasure phase lets go of exactly what it staged when it fails — 21 Dec 2026, the third rule on
/// <c>IDataErasureProvider</c>.
/// <para>
/// <c>AccountErasureService</c> carries on past a provider that throws, and the caller then saves the
/// shared context. A phase that left its changes staged would have them written by that save — or would
/// fail it again, taking the caller's own pending work with it. These run against the real context and
/// its real save path.
/// </para>
/// </summary>
public sealed class ErasureStagingTests
{
    [Fact]
    public async Task A_phase_that_saves_commits_what_it_staged()
    {
        using var host = new SoftDeleteTestHost();

        var id = host.Seed(SoftDeleteTestOrder.Create("ORD-STAGED"));

        using (var context = host.NewContext())
        {
            await context.SaveStagedAsync(() =>
            {
                new ErasurePurge(context).Purge(SoftDeleteTestHost.Load(context, id)!);
                return Task.CompletedTask;
            });

            context.ChangeTracker.Entries().Should().NotContain(entry => entry.State != EntityState.Unchanged,
                "nothing is left waiting once the phase has saved");
        }

        using (var context = host.NewContext())
        {
            SoftDeleteTestHost.Load(context, id).Should().BeNull();
        }
    }

    /// <summary>
    /// The save fails — a concurrency conflict, as when another request changed the row first. What the
    /// phase staged is let go; what the caller had pending before it is kept, and the caller's own save
    /// then writes that and nothing of the phase's.
    /// </summary>
    [Fact]
    public async Task A_phase_whose_save_fails_lets_go_of_its_own_changes_and_nobody_elses()
    {
        using var host = new SoftDeleteTestHost();

        var contested = host.Seed(SoftDeleteTestOrder.Create("ORD-CONTESTED"));

        using var shared = host.NewContext();

        // The caller's pending work, staged before any provider runs.
        var callers = SoftDeleteTestOrder.Create("ORD-CALLER");
        shared.Add(callers);

        var stale = SoftDeleteTestHost.Load(shared, contested)!;

        using (var other = host.NewContext())
        {
            var current = SoftDeleteTestHost.Load(other, contested)!;
            current.Touch();
            other.SaveChanges();
        }

        var phases = SoftDeleteTestOrder.Create("ORD-PHASE");

        var failing = () => shared.SaveStagedAsync(() =>
        {
            shared.Remove(stale);
            shared.Add(phases);
            return Task.CompletedTask;
        });

        await failing.Should().ThrowAsync<ConcurrencyConflictException>(
            "the failure goes on to the caller, which records it and carries on");

        shared.Entry(stale).State.Should().Be(EntityState.Detached);
        shared.Entry(phases).State.Should().Be(EntityState.Detached);
        shared.Entry(callers).State.Should().Be(EntityState.Added, "the caller's work is not the phase's to drop");

        // The caller's save: its own work, and none of the failed phase's.
        await shared.SaveChangesAsync();

        using var check = host.NewContext();

        check.Set<SoftDeleteTestOrder>().IgnoreQueryFilters().Select(order => order.Reference)
            .Should().BeEquivalentTo(new[] { "ORD-CONTESTED", "ORD-CALLER" });
        SoftDeleteTestHost.Load(check, contested)!.IsDeleted.Should().BeFalse();
    }

    /// <summary>A phase that throws before it saves stages nothing the caller would then write.</summary>
    [Fact]
    public async Task A_phase_that_throws_while_staging_leaves_nothing_staged()
    {
        using var host = new SoftDeleteTestHost();

        var id = host.Seed(SoftDeleteTestOrder.Create("ORD-HALF"));

        using var shared = host.NewContext();

        var failing = () => shared.SaveStagedAsync(() =>
        {
            new ErasurePurge(shared).Purge(SoftDeleteTestHost.Load(shared, id)!);
            throw new InvalidOperationException("The provider failed half-way.");
        });

        await failing.Should().ThrowAsync<InvalidOperationException>();

        shared.ChangeTracker.Entries().Should().NotContain(
            entry => entry.State == EntityState.Deleted || entry.State == EntityState.Modified || entry.State == EntityState.Added);

        await shared.SaveChangesAsync();

        using var check = host.NewContext();

        SoftDeleteTestHost.Load(check, id).Should().NotBeNull("the half-staged purge was never written");
    }
}
