using Diaspora.Domain.Abstractions;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Persistence.Outbox;
using Diaspora.Platform.Messaging.Outbox.Model;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Primitives;
using Diaspora.UnitTests.Platform.Outbox;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit;

namespace Diaspora.UnitTests.Persistence.Transactions;

/// <summary>
/// The connection is lost while something is being saved, and the strategy tries again (26 Dec 2026).
/// <para>
/// The second try used to be called an exact repeat of the first. It was not. A save took its events off their entities
/// before it wrote, so the second try wrote the row and told nobody. A command ran again from its first line, beside
/// everything the first run had left in the change tracker: its row was written twice, and what it had changed was
/// changed again.
/// </para>
/// <para>
/// A save is still tried again, because all it does is to write what the tracker holds. A handler is not: a command's,
/// or an event's.
/// </para>
/// </summary>
public sealed class LostConnectionTests
{
    // ── A save: tried again, and what happened is told ───────────────────

    /// <summary>An order and its line are two rows, and the connection can be lost at either.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_save_that_is_tried_again_tells_what_happened(int lostAtRow)
    {
        var told = new RecordingDomainEventDispatcher();
        using var host = new TransactionTestHost(eventDispatcher: told);
        using var context = host.NewContext();

        context.Add(NewOrder("ORD-1"));
        host.Faults.FailWrite(lostAtRow);

        await context.SaveChangesAsync();

        host.Faults.StatementFailures.Should().Be(1, "the connection really was lost");
        (Orders: host.CountOrders(), Told: told.Dispatched.Count).Should().Be((1, 1));
    }

    /// <summary>The message about an order commits with the order, so it has to be there after the second try as well.</summary>
    [Fact]
    public async Task A_save_that_is_tried_again_sends_its_message()
    {
        var handler = new Handler();
        using var host = new TransactionTestHost(eventDispatcher: handler);
        using var context = host.NewContext();

        handler.Handles = _ => host.OutboxWriter(context).Enqueue(OutboxMessageBuilder.NewEvent("placed"));
        context.Add(NewOrder("ORD-2"));
        host.Faults.FailWrite();

        await context.SaveChangesAsync();

        host.Faults.StatementFailures.Should().Be(1);
        (Orders: host.CountOrders(), Messages: host.CountOutboxMessages()).Should().Be((1, 1));
    }

    /// <summary>
    /// A sweep goes on when one row could not be saved, and its next save writes that row too. What happened to it is
    /// told then, and not before.
    /// </summary>
    [Fact]
    public async Task What_happened_is_told_by_the_save_that_writes_it()
    {
        var told = new RecordingDomainEventDispatcher();
        using var host = new TransactionTestHost(maxRetryCount: 0, eventDispatcher: told);
        using var context = host.NewContext();

        context.Add(NewOrder("ORD-3"));
        host.Faults.FailWrite();

        await context.Awaiting(saving => saving.SaveChangesAsync()).Should().ThrowAsync<RetryLimitExceededException>();

        (Orders: host.CountOrders(), Told: told.Dispatched.Count).Should().Be((0, 0));

        await context.SaveChangesAsync();

        (Orders: host.CountOrders(), Told: told.Dispatched.Count).Should().Be((1, 1));
    }

    /// <summary>
    /// A row that is really deleted leaves the tracker with the write that deletes it. What happened to it is told all
    /// the same.
    /// </summary>
    [Fact]
    public async Task What_happened_to_a_row_that_is_really_deleted_is_told()
    {
        var told = new RecordingDomainEventDispatcher();
        using var host = new TransactionTestHost(eventDispatcher: told);
        using var context = host.NewContext();
        var order = SoftDeleteTestOrder.Create("ORD-4");

        context.Add(order);
        await context.SaveChangesAsync();

        order.AddDomainEvent(new OrderPlaced(Guid.NewGuid(), host.Clock.UtcNow));
        new ErasurePurge(context).Purge(order);
        host.Faults.FailWrite();

        await context.SaveChangesAsync();

        host.Faults.StatementFailures.Should().Be(1);
        (Orders: host.CountOrders(), Told: told.Dispatched.Count).Should().Be((0, 1));
    }

    /// <summary>
    /// When the network goes silent, the server holds what the first try wrote until it notices. The second one would
    /// wait for it at a receipt with the same id.
    /// </summary>
    [Fact]
    public async Task Each_try_of_a_save_has_a_receipt_of_its_own()
    {
        using var host = new TransactionTestHost(eventDispatcher: new RecordingDomainEventDispatcher());
        using var context = host.NewContext();

        context.Add(NewOrder("ORD-14"));
        host.Faults.Receipts.Clear();
        host.Faults.FailNextStatement(times: 2);

        await context.SaveChangesAsync();

        host.Faults.Receipts.Should().HaveCount(3).And.OnlyHaveUniqueItems();
        (Orders: host.CountOrders(), Receipts: host.CountReceipts()).Should().Be((1, 1));
    }

    /// <summary>
    /// Once it has written, the tracker takes the rows for saved. Another try would write nothing and be called a
    /// success, so there is none.
    /// </summary>
    [Fact]
    public async Task A_save_whose_commit_never_arrives_is_refused()
    {
        using var host = new TransactionTestHost(eventDispatcher: new RecordingDomainEventDispatcher());
        using var context = host.NewContext();

        context.Add(SoftDeleteTestOrder.Create("ORD-5"));
        host.Faults.FailCommit();

        var refusal = await Record.ExceptionAsync(() => context.SaveChangesAsync());

        host.CountOrders().Should().Be(0);
        refusal.Should().BeOfType<TransientTransactionFailureException>();
    }

    /// <summary>The order was written, and the connection is lost at the message about it, which is the third row.</summary>
    [Fact]
    public async Task A_save_whose_message_cannot_be_written_is_refused()
    {
        var handler = new Handler();
        using var host = new TransactionTestHost(eventDispatcher: handler);
        using var context = host.NewContext();

        handler.Handles = _ => host.OutboxWriter(context).Enqueue(OutboxMessageBuilder.NewEvent("placed"));
        context.Add(NewOrder("ORD-6"));
        host.Faults.FailWrite(3);

        var refusal = await Record.ExceptionAsync(() => context.SaveChangesAsync());

        (Orders: host.CountOrders(), Messages: host.CountOutboxMessages()).Should().Be((0, 0));
        refusal.Should().BeOfType<TransientTransactionFailureException>();
    }

    /// <summary>A sweep sends a command and then saves something itself, on the same context.</summary>
    [Fact]
    public async Task A_save_after_a_command_is_tried_again_like_any_other()
    {
        using var host = new TransactionTestHost(eventDispatcher: new RecordingDomainEventDispatcher());
        using var context = host.NewContext();

        await context.ExecuteTransactionalAsync(_ => Task.FromResult(0));

        context.Add(NewOrder("ORD-7"));
        host.Faults.FailWrite();

        await context.SaveChangesAsync();

        host.Faults.StatementFailures.Should().Be(1);
        host.CountOrders().Should().Be(1);
    }

    // ── A handler: started once ──────────────────────────────────────────

    /// <summary>The request fails and says so. Nothing is saved and nobody is told, and asking again does it once.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_command_that_loses_the_connection_while_it_writes_is_not_run_again(int lostAtRow)
    {
        var told = new RecordingDomainEventDispatcher();
        using var host = new TransactionTestHost(eventDispatcher: told);
        var runs = 0;

        host.Faults.FailWrite(lostAtRow);

        var refusal = await Record.ExceptionAsync(PlaceAsync);

        Everything().Should().Be((1, 0, 0, 0));
        refusal.Should().BeOfType<TransientTransactionFailureException>().Which.Attempts.Should().Be(1);

        await PlaceAsync();

        Everything().Should().Be((2, 1, 1, 1));

        async Task PlaceAsync()
        {
            using var context = host.NewContext();

            await context.ExecuteTransactionalAsync(token =>
            {
                runs++;
                context.Add(NewOrder("ORD-8"));
                host.OutboxWriter(context).Enqueue(OutboxMessageBuilder.NewEvent("placed"));

                return context.SaveChangesAsync(token);
            });
        }

        (int Runs, int Orders, int Messages, int Told) Everything() =>
            (runs, host.CountOrders(), host.CountOutboxMessages(), told.Dispatched.Count);
    }

    /// <summary>What a command loads the second time is what it changed the first time, so it changed it twice.</summary>
    [Fact]
    public async Task A_command_that_loses_the_connection_does_not_change_a_row_twice()
    {
        using var host = new TransactionTestHost();

        using (var seed = host.NewContext())
        {
            seed.Add(SoftDeleteTestOrder.Create("ORD-9"));
            await seed.SaveChangesAsync();
        }

        host.Faults.FailWrite();

        var refusal = await Record.ExceptionAsync(PayAsync);

        ReferenceOnDisk().Should().Be("ORD-9");
        refusal.Should().BeOfType<TransientTransactionFailureException>();

        await PayAsync();

        ReferenceOnDisk().Should().Be("ORD-9, paid");

        async Task PayAsync()
        {
            using var context = host.NewContext();

            await context.ExecuteTransactionalAsync(async token =>
            {
                var order = await context.Set<SoftDeleteTestOrder>().SingleAsync(token);

                order.Rename($"{order.Reference}, paid");

                return await context.SaveChangesAsync(token);
            });
        }

        string ReferenceOnDisk()
        {
            using var context = host.NewContext();

            return context.Set<SoftDeleteTestOrder>().Single().Reference;
        }
    }

    /// <summary>
    /// Nor when it had written nothing yet. What it had read, asked of somebody else or remembered is known to nobody
    /// but itself.
    /// </summary>
    [Fact]
    public async Task A_command_that_loses_the_connection_before_it_writes_is_not_run_again()
    {
        using var host = new TransactionTestHost();
        using var context = host.NewContext();
        var runs = 0;

        host.Faults.FailBeforeSave();

        var refusal = await Record.ExceptionAsync(() => context.ExecuteTransactionalAsync(token =>
        {
            runs++;
            host.Faults.ThrowIfFailingBeforeSave();
            context.Add(NewOrder("ORD-10"));

            return context.SaveChangesAsync(token);
        }));

        (Runs: runs, Orders: host.CountOrders()).Should().Be((1, 0));
        refusal.Should().BeOfType<TransientTransactionFailureException>();
    }

    /// <summary>
    /// The usual way to lose one: the database restarted or went to sleep while nobody used the connection. It is found
    /// before the command begins, so nobody notices.
    /// </summary>
    [Fact]
    public async Task A_connection_that_died_while_nobody_used_it_is_replaced_before_a_command_begins()
    {
        var told = new RecordingDomainEventDispatcher();
        using var host = new TransactionTestHost(eventDispatcher: told);
        using var context = host.NewContext();
        var runs = 0;

        host.Faults.FailNextStatement(times: 2);

        await context.ExecuteTransactionalAsync(token =>
        {
            runs++;
            context.Add(NewOrder("ORD-11"));

            return context.SaveChangesAsync(token);
        });

        host.Faults.StatementFailures.Should().Be(2);
        (Runs: runs, Orders: host.CountOrders(), Told: told.Dispatched.Count).Should().Be((1, 1, 1));
    }

    /// <summary>
    /// An event can be raised where nothing is changed. Its handler then runs before anything was written, and what it
    /// adds is not saved by a second try that has forgotten the event.
    /// </summary>
    [Fact]
    public async Task A_handler_of_an_event_is_not_run_again_either()
    {
        var handler = new Handler();
        using var host = new TransactionTestHost(eventDispatcher: handler);
        using var context = host.NewContext();
        var order = SoftDeleteTestOrder.Create("ORD-12");
        var heard = 0;

        context.Add(order);
        await context.SaveChangesAsync();

        handler.Handles = _ =>
        {
            if (++heard == 1)
            {
                context.Add(NewOrder("ORD-13"));
            }
        };

        order.AddDomainEvent(new OrderPlaced(Guid.NewGuid(), host.Clock.UtcNow));
        host.Faults.FailWrite();

        var refusal = await Record.ExceptionAsync(() => context.SaveChangesAsync());

        (Heard: heard, Orders: host.CountOrders()).Should().Be((1, 1));
        refusal.Should().BeOfType<TransientTransactionFailureException>();
    }

    // ── Work that goes on afterwards, on the same context ────────────────

    /// <summary>
    /// The outbox gives a message up, loses the connection, and goes on with the next one. The message is still there and
    /// will be given up again, so the letter about it must not be written by a later save.
    /// </summary>
    [Fact]
    public async Task A_message_that_is_given_up_is_set_aside_once()
    {
        using var host = new TransactionTestHost();
        using var context = host.NewContext();
        var store = new EfOutboxStore(context);

        host.OutboxWriter(context).Enqueue(OutboxMessageBuilder.NewEvent("doomed"));
        await context.SaveChangesAsync();

        var message = await context.Set<OutboxMessage>().AsNoTracking().SingleAsync();

        host.Faults.FailWrite();

        var refusal = await Record.ExceptionAsync(GiveUpAsync);

        await store.RecordAttemptAsync(OutboxDeliveryAttempt.Record(
            message.MessageId, message.Sequence, message.EventType, 1, host.Clock.UtcNow, 1, false, "gave up", "worker"));

        (Letters: CountLetters(), Messages: host.CountOutboxMessages()).Should().Be((0, 1));
        refusal.Should().BeOfType<TransientTransactionFailureException>();

        await GiveUpAsync();

        (Letters: CountLetters(), Messages: host.CountOutboxMessages()).Should().Be((1, 0));

        Task GiveUpAsync() => store.DeadLetterAsync(
            message.Sequence, OutboxDeadLetterReason.MaxAttemptsExceeded, "gave up", host.Clock.UtcNow);

        int CountLetters()
        {
            using var reading = host.NewContext();

            return reading.Set<OutboxDeadLetter>().Count();
        }
    }

    private static SoftDeleteTestOrder NewOrder(string reference)
    {
        var order = SoftDeleteTestOrder.Create(reference).WithLines(("SKU-1", 1));

        order.AddDomainEvent(new OrderPlaced(Guid.NewGuid(), new DateTimeOffset(2026, 7, 29, 12, 0, 0, TimeSpan.Zero)));

        return order;
    }

    private sealed record OrderPlaced(Guid EventId, DateTimeOffset OccurredAt) : IDomainEvent;

    /// <summary>Does something about each event, on the context that is being saved, as a real handler does.</summary>
    private sealed class Handler : IDomainEventDispatcher
    {
        public Action<IDomainEvent> Handles { get; set; } = _ => { };

        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
        {
            foreach (var domainEvent in domainEvents)
            {
                Handles(domainEvent);
            }

            return Task.CompletedTask;
        }
    }
}
