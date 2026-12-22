using Diaspora.Domain.Abstractions;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Primitives;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit;

namespace Diaspora.UnitTests.Persistence;

/// <summary>
/// A failed erasure phase can be tried again, and the second attempt works from what the database holds
/// — 22 Dec 2026.
/// <para>
/// One save on this platform is a loop inside one transaction: the phase's own rows are written and
/// <em>accepted</em>, then the events they raised are answered, then whatever the answers changed is
/// written. When that last write loses a race the whole transaction rolls back, and the rows of the first
/// round are left in the change tracker as they would have been had it committed: unchanged, and wrong.
/// A second attempt that found them there would see the work as done and report an erasure that never
/// reached the database.
/// </para>
/// </summary>
public sealed class ErasureStagingRetryTests
{
    /// <summary>
    /// The first round writes the phase's change; the second, a handler's change to another order, loses a
    /// race. Nothing was committed, so nothing the phase wrote may survive in the tracker either: not the
    /// renamed order, not its replaced address, not its renamed line.
    /// </summary>
    [Fact]
    public async Task A_phase_whose_save_fails_after_its_own_rows_were_written_lets_go_of_those_rows_too()
    {
        using var host = new SoftDeleteTestHost();

        var theirs = host.Seed(SoftDeleteTestOrder.Create("ORD-THEIRS").WithLines(("SKU-1", 1), ("SKU-2", 2)));
        var counted = host.Seed(SoftDeleteTestOrder.Create("ORD-COUNTED"));

        var settlement = new SettlementThatLosesARace(host, counted, races: 1);

        using var context = host.NewContext(dispatcher: settlement);
        settlement.Attach(context);

        var failing = () => EraseAsync(context, theirs);

        await failing.Should().ThrowAsync<ConcurrencyConflictException>();

        // What the database holds: nothing of the failed phase.
        using (var check = host.NewContext())
        {
            var held = SoftDeleteTestHost.Load(check, theirs)!;
            held.Reference.Should().Be("ORD-THEIRS", "the transaction rolled back");
            held.ShippingAddress.City.Should().Be("Port Louis");
            held.Lines.Select(line => line.Sku).Should().BeEquivalentTo(["SKU-1", "SKU-2"]);
        }

        // And what the same context finds when it is asked again: the same rows, not the phase's copies.
        var again = SoftDeleteTestHost.Load(context, theirs)!;
        again.Reference.Should().Be("ORD-THEIRS");
        again.ShippingAddress.City.Should().Be("Port Louis");
        again.Lines.Select(line => line.Sku).Should().BeEquivalentTo(["SKU-1", "SKU-2"]);

        // So the second attempt has the work still to do, does it, and commits it.
        await EraseAsync(context, theirs);

        using (var check = host.NewContext())
        {
            var erased = SoftDeleteTestHost.Load(check, theirs)!;
            erased.Reference.Should().Be("ERASED");
            erased.ShippingAddress.City.Should().Be("Nowhere");
            erased.Lines.Should().HaveCount(2);
            erased.Lines.Should().ContainSingle(line => line.Sku == "ERASED", "whichever line came first was renamed once");

            SoftDeleteTestHost.Load(check, counted)!.Reference.Should().Be("SETTLED", "the handler's change landed with it");
        }

        settlement.Answered.Should().Be(2, "each attempt raised its event afresh");
    }

    /// <summary>
    /// A row taken out of an aggregate that is otherwise unchanged. The aggregate's own row never moved, so
    /// only the removed row says what the phase did — and it is gone from the tracker once it is accepted.
    /// The aggregate has to be let go with it, or it would go on saying the row is gone.
    /// </summary>
    [Fact]
    public async Task A_row_the_failed_phase_took_out_of_an_aggregate_is_found_in_it_again()
    {
        using var host = new SoftDeleteTestHost();

        var theirs = host.Seed(SoftDeleteTestOrder.Create("ORD-LINES").WithLines(("SKU-1", 1), ("SKU-2", 2)));
        var counted = host.Seed(SoftDeleteTestOrder.Create("ORD-COUNTED"));

        var settlement = new SettlementThatLosesARace(host, counted, races: 1);

        using var context = host.NewContext(dispatcher: settlement);
        settlement.Attach(context);

        // Read before the phase, as a provider's plan is.
        var planned = SoftDeleteTestHost.Load(context, theirs)!;

        var failing = () => context.SaveStagedAsync(() =>
        {
            context.Remove(planned.Lines[0]);
            planned.AddDomainEvent(new OrderErased());

            return Task.CompletedTask;
        });

        await failing.Should().ThrowAsync<ConcurrencyConflictException>();

        context.Entry(planned).State.Should().Be(EntityState.Detached);
        SoftDeleteTestHost.Load(context, theirs)!.Lines.Select(line => line.Sku)
            .Should().BeEquivalentTo(["SKU-1", "SKU-2"], "the removal rolled back with everything else");
    }

    /// <summary>
    /// The sweep holds the account it is erasing, loaded before any provider ran, and Identity anonymises
    /// that very instance. A phase that failed must not take it away.
    /// </summary>
    [Fact]
    public async Task What_the_caller_was_holding_before_the_phase_stays_the_callers()
    {
        using var host = new SoftDeleteTestHost();

        var theirs = host.Seed(SoftDeleteTestOrder.Create("ORD-THEIRS").WithLines(("SKU-1", 1)));
        var counted = host.Seed(SoftDeleteTestOrder.Create("ORD-COUNTED"));
        var account = host.Seed(SoftDeleteTestOrder.Create("ORD-ACCOUNT").WithLines(("SKU-A", 1)));

        var settlement = new SettlementThatLosesARace(host, counted, races: 1);

        using var context = host.NewContext(dispatcher: settlement);
        settlement.Attach(context);

        var held = SoftDeleteTestHost.Load(context, account)!;

        var failing = () => EraseAsync(context, theirs);
        await failing.Should().ThrowAsync<ConcurrencyConflictException>();

        context.Entry(held).State.Should().Be(EntityState.Unchanged, "the phase never touched it");
        SoftDeleteTestHost.Load(context, account).Should().BeSameAs(held);

        // And the caller's own change to it, made after the failure, is still the one that is saved.
        held.Rename("ORD-ACCOUNT-ERASED");
        await context.SaveChangesAsync();

        using var check = host.NewContext();
        SoftDeleteTestHost.Load(check, account)!.Reference.Should().Be("ORD-ACCOUNT-ERASED");
    }

    /// <summary>One attempt, as a provider makes it: read, then stage and save.</summary>
    private static async Task EraseAsync(DiasporaDbContext context, SoftDeleteTestOrderId id)
    {
        var order = SoftDeleteTestHost.Load(context, id)!;

        if (order.Reference == "ERASED")
        {
            return;
        }

        await context.SaveStagedAsync(() =>
        {
            order.Rename("ERASED");
            order.MoveTo("Nowhere", "00000");
            order.RenameFirstLine("ERASED");
            order.Touch();
            order.AddDomainEvent(new OrderErased());

            return Task.CompletedTask;
        });
    }

    private sealed record OrderErased : DomainEvent;

    /// <summary>
    /// A handler that settles a counter on another aggregate, as the platform's do, and finds, the first
    /// <paramref name="races"/> times, that somebody else changed it between its read and its write.
    /// </summary>
    private sealed class SettlementThatLosesARace(SoftDeleteTestHost host, SoftDeleteTestOrderId counted, int races)
        : IDomainEventDispatcher
    {
        private DiasporaDbContext? _context;
        private int _left = races;

        public int Answered { get; private set; }

        public void Attach(DiasporaDbContext context) => _context = context;

        public async Task DispatchAsync(
            IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
        {
            foreach (var _ in domainEvents.OfType<OrderErased>())
            {
                Answered++;

                var order = await _context!.Set<SoftDeleteTestOrder>()
                    .FirstAsync(candidate => candidate.Id == counted, cancellationToken);

                order.Rename("SETTLED");

                if (_left-- > 0)
                {
                    // Somebody else's edit between this handler's read and its write. SQLite has one
                    // connection here, so the edit joins the transaction under way; the token it moves on
                    // is what the handler's write then misses, exactly as an edit committed elsewhere would
                    // have it miss.
                    using var other = host.NewContext();
                    await other.Database.UseTransactionAsync(
                        _context.Database.CurrentTransaction!.GetDbTransaction(), cancellationToken);

                    SoftDeleteTestHost.Load(other, counted)!.Touch();
                    await other.SaveChangesAsync(cancellationToken);
                }
            }
        }
    }
}
