using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.UnitTests.Persistence;

/// <summary>
/// A real delete, for an erasure — 21 Dec 2026.
/// <para>
/// Until this, <c>Remove()</c> on a soft-deletable aggregate was always an update: the row stayed with
/// every word in it, and modules may not <c>ExecuteDelete</c>, so nothing soft-deletable on the platform
/// could be deleted at all. These run against the real context, through the same save path and the same
/// soft-delete conversion every module saves through, over an aggregate that owns every shape EF
/// cascades differently.
/// </para>
/// </summary>
public sealed class ErasurePurgeTests
{
    [Fact]
    public void A_purged_row_is_really_gone_with_everything_it_owns()
    {
        using var host = new SoftDeleteTestHost();

        var purged = host.Seed(SoftDeleteTestOrder.Create("ORD-PURGE").WithLines(("SKU-1", 1), ("SKU-2", 2)));
        var kept = host.Seed(SoftDeleteTestOrder.Create("ORD-KEPT").WithLines(("SKU-3", 3)));

        using (var context = host.NewContext())
        {
            new ErasurePurge(context).Purge(SoftDeleteTestHost.Load(context, purged)!);

            context.SaveChanges();
        }

        using (var context = host.NewContext())
        {
            SoftDeleteTestHost.Load(context, purged, includeDeleted: true)
                .Should().BeNull("a purge deletes the row; it does not hide it");

            context.Set<SoftDeleteTestOrder>().IgnoreQueryFilters().Should().ContainSingle()
                .Which.Id.Should().Be(kept);

            LineCount(context).Should().Be(1, "the purged order's lines went with it and the other order's stayed");
        }
    }

    [Fact]
    public void A_plain_remove_still_soft_deletes()
    {
        using var host = new SoftDeleteTestHost();

        var id = host.Seed(SoftDeleteTestOrder.Create("ORD-SOFT").WithLines(("SKU-1", 1), ("SKU-2", 2)));

        using (var context = host.NewContext())
        {
            context.Remove(SoftDeleteTestHost.Load(context, id)!);

            context.SaveChanges();
        }

        using (var context = host.NewContext())
        {
            var order = SoftDeleteTestHost.Load(context, id, includeDeleted: true);

            order.Should().NotBeNull("a module's delete is still soft");
            order!.IsDeleted.Should().BeTrue();
            order.Lines.Should().HaveCount(2);
            LineCount(context).Should().Be(2);
        }
    }

    [Fact]
    public void The_purge_set_is_empty_after_the_save_and_a_later_remove_is_soft_again()
    {
        using var host = new SoftDeleteTestHost();

        var purged = host.Seed(SoftDeleteTestOrder.Create("ORD-PURGE"));
        var later = host.Seed(SoftDeleteTestOrder.Create("ORD-LATER"));

        using (var context = host.NewContext())
        {
            new ErasurePurge(context).Purge(SoftDeleteTestHost.Load(context, purged)!);

            context.PendingPurgeCount.Should().Be(1);

            context.SaveChanges();

            context.PendingPurgeCount.Should().Be(0, "the set clears once the save has accepted it");

            context.Remove(SoftDeleteTestHost.Load(context, later)!);

            context.SaveChanges();
        }

        using (var context = host.NewContext())
        {
            SoftDeleteTestHost.Load(context, purged, includeDeleted: true).Should().BeNull();

            SoftDeleteTestHost.Load(context, later, includeDeleted: true)!.IsDeleted
                .Should().BeTrue("a remove after the purge's save is an ordinary soft delete");
        }
    }

    [Fact]
    public void Nothing_is_deleted_until_the_callers_save()
    {
        using var host = new SoftDeleteTestHost();

        var id = host.Seed(SoftDeleteTestOrder.Create("ORD-UNSAVED"));

        using (var context = host.NewContext())
        {
            new ErasurePurge(context).Purge(SoftDeleteTestHost.Load(context, id)!);
        }

        using (var context = host.NewContext())
        {
            SoftDeleteTestHost.Load(context, id).Should().NotBeNull(
                "a purge is staged on the caller's unit of work, so a provider that throws before its save deletes nothing");
        }
    }

    private static int LineCount(DiasporaDbContext context)
    {
        // Owned rows have no set of their own to count through, so the table is counted directly. The
        // name comes from the model, never from input.
        var table = context.Model.FindEntityType(typeof(SoftDeleteTestLine))!.GetTableName();
        var sql = "SELECT COUNT(*) AS \"Value\" FROM \"" + table + "\"";

        return context.Database.SqlQueryRaw<int>(sql).Single();
    }
}
