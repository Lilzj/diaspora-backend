using Diaspora.Domain.Abstractions;
using Diaspora.SharedKernel.Primitives;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Persistence.Transactions;

/// <summary>
/// Two transactions wait for each other, and the database ends one of them (26 Dec 2026).
/// <para>
/// The driver counts that among the failures worth trying again, beside a lost connection. For whoever sent the request
/// it is something else: somebody was faster. A handler that loses a deadlock is not run again either, and is answered
/// like one whose row was changed first, with a conflict. <c>PostgresRaceTests</c> has the real thing.
/// </para>
/// </summary>
public sealed class DeadlockTests
{
    /// <summary>An order and its line are two rows, and either can be the one that somebody else is writing too.</summary>
    [Theory]
    [InlineData(1, DeadlockTestException.Deadlock)]
    [InlineData(2, DeadlockTestException.Deadlock)]
    [InlineData(1, "40001")]
    public async Task A_command_that_loses_a_deadlock_is_a_lost_race_and_not_run_again(int lostAtRow, string sqlState)
    {
        using var host = new TransactionTestHost();
        var runs = 0;

        host.Faults.LoseDeadlockAtWrite(lostAtRow, sqlState);

        var refusal = await Record.ExceptionAsync(PlaceAsync);

        (Runs: runs, Orders: host.CountOrders()).Should().Be((1, 0));
        refusal.Should().BeOfType<ConcurrencyConflictException>()
            .Which.GetBaseException().Should().BeOfType<DeadlockTestException>("the log has to say what it was");

        await PlaceAsync();

        (Runs: runs, Orders: host.CountOrders()).Should().Be((2, 1));

        async Task PlaceAsync()
        {
            using var context = host.NewContext();

            await context.ExecuteTransactionalAsync(token =>
            {
                runs++;
                context.Add(NewOrder("ORD-1"));

                return context.SaveChangesAsync(token);
            });
        }
    }

    /// <summary>The answer does not depend on how far the command had come. What it had saved is taken back.</summary>
    [Fact]
    public async Task A_command_that_loses_a_deadlock_after_it_has_saved_is_a_lost_race_too()
    {
        using var host = new TransactionTestHost();
        using var context = host.NewContext();

        var refusal = await Record.ExceptionAsync(() => context.ExecuteTransactionalAsync(async token =>
        {
            context.Add(NewOrder("ORD-2"));
            await context.SaveChangesAsync(token);

            context.Add(NewOrder("ORD-3"));
            host.Faults.LoseDeadlockAtWrite();

            return await context.SaveChangesAsync(token);
        }));

        host.CountOrders().Should().Be(0);
        refusal.Should().BeOfType<ConcurrencyConflictException>();
    }

    /// <summary>A save writes what the tracker holds, and by the second try the other transaction has finished.</summary>
    [Fact]
    public async Task A_save_that_loses_a_deadlock_is_tried_again()
    {
        var told = new RecordingDomainEventDispatcher();
        using var host = new TransactionTestHost(eventDispatcher: told);
        using var context = host.NewContext();
        var order = NewOrder("ORD-4");

        order.AddDomainEvent(new OrderPlaced(Guid.NewGuid(), host.Clock.UtcNow));
        context.Add(order);
        host.Faults.LoseDeadlockAtWrite();

        await context.SaveChangesAsync();

        host.Faults.StatementFailures.Should().Be(1);
        (Orders: host.CountOrders(), Told: told.Dispatched.Count).Should().Be((1, 1));
    }

    /// <summary>A handler of an event is somebody too. By the time its row is on the way, it has begun.</summary>
    [Fact]
    public async Task A_save_whose_handler_loses_a_deadlock_is_a_lost_race()
    {
        var handler = new ActingDomainEventDispatcher();
        using var host = new TransactionTestHost(eventDispatcher: handler);
        using var context = host.NewContext();
        var order = NewOrder("ORD-5");
        var heard = 0;

        handler.Handles = _ =>
        {
            heard++;
            context.Add(NewOrder("ORD-6"));
            host.Faults.LoseDeadlockAtWrite();
        };

        order.AddDomainEvent(new OrderPlaced(Guid.NewGuid(), host.Clock.UtcNow));
        context.Add(order);

        var refusal = await Record.ExceptionAsync(() => context.SaveChangesAsync());

        (Heard: heard, Orders: host.CountOrders()).Should().Be((1, 0));
        refusal.Should().BeOfType<ConcurrencyConflictException>();
    }

    private static SoftDeleteTestOrder NewOrder(string reference) =>
        SoftDeleteTestOrder.Create(reference).WithLines(("SKU-1", 1));

    private sealed record OrderPlaced(Guid EventId, DateTimeOffset OccurredAt) : IDomainEvent;
}
