using Diaspora.Persistence;
using Diaspora.Persistence.Atomic;
using Diaspora.Persistence.Auditing;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.UnitTests.Persistence;

/// <summary>
/// Authorship stamps and an erasure — 21 Dec 2026.
/// <para>
/// Every save stamps the acting member into <c>CreatedBy</c>, <c>ModifiedBy</c> and <c>DeletedBy</c>. During
/// a member's own erasure the acting member is the member, so the erasure would write their identifier onto
/// every row it touched — other members' rows included. While the scope is erasing, the save stamps nobody.
/// The stamps written before the erasure are the scrubber's, and it has to recognise both forms the platform
/// writes: the <c>UserId { Value = … }</c> debug string from the save path, and the bare identifier.
/// </para>
/// </summary>
public sealed class ErasureStampTests
{
    private static readonly UserId Member = UserId.From(Guid.Parse("7b1f9a52-3c4e-4d1a-9f0e-2a6b8c4d5e61"));
    private static readonly UserId Other = UserId.From(Guid.Parse("0c2d3e4f-5a6b-4c7d-8e9f-a0b1c2d3e4f5"));

    [Fact]
    public void While_an_erasure_is_under_way_no_row_the_save_touches_is_stamped_with_the_member()
    {
        using var host = new SoftDeleteTestHost(currentUser: Other);
        var (theirs, mine) = SeedOneEach(host);

        var erasure = new ErasureContext();
        erasure.Begin(Member.Value);

        TouchAll(host, erasure, theirs, mine);

        using var context = host.NewContext();
        var rows = context.Set<SoftDeleteTestOrder>().IgnoreQueryFilters().AsNoTracking().ToList();

        var edited = rows.Single(row => row.Id == theirs);
        edited.ModifiedBy.Should().BeNull("another member's row the erasure changed names nobody");
        edited.CreatedBy.Should().Be(Other.ToString(), "who created it is not the erasure's to change");

        var removed = rows.Single(row => row.Id == mine);
        removed.IsDeleted.Should().BeTrue();
        removed.DeletedBy.Should().BeNull("the member's own row the erasure removed names nobody either");

        rows.Single(row => row.Reference == "NEW").CreatedBy.Should().BeNull();

        rows.SelectMany(row => new[] { row.ModifiedBy, row.DeletedBy })
            .Should().NotContain(stamp => stamp != null && stamp.Contains(Member.Value.ToString()));
    }

    [Fact]
    public void Outside_an_erasure_the_save_stamps_the_acting_member_as_it_always_has()
    {
        using var host = new SoftDeleteTestHost(currentUser: Other);
        var (theirs, mine) = SeedOneEach(host);

        // A context with an erasure context that never began: the switch, not its presence, decides.
        TouchAll(host, new ErasureContext(), theirs, mine);

        using var context = host.NewContext();
        var rows = context.Set<SoftDeleteTestOrder>().IgnoreQueryFilters().AsNoTracking().ToList();

        // The save path writes the record's debug string, not the bare identifier.
        Member.ToString().Should().Be($"UserId {{ Value = {Member.Value} }}");

        rows.Single(row => row.Id == theirs).ModifiedBy.Should().Be(Member.ToString());
        rows.Single(row => row.Id == mine).DeletedBy.Should().Be(Member.ToString());
        rows.Single(row => row.Reference == "NEW").CreatedBy.Should().Be(Member.ToString());
    }

    [Fact]
    public async Task The_scrubber_clears_both_forms_of_the_members_stamp_and_leaves_everyone_else_alone()
    {
        using var host = new SoftDeleteTestHost(currentUser: Member);

        // The debug string, from the save path.
        var created = host.Seed(SoftDeleteTestOrder.Create("CREATED-BY-MEMBER"));

        host.CurrentUser.UserId = Other;
        var deleted = host.Seed(SoftDeleteTestOrder.Create("DELETED-BY-MEMBER"));
        var others = host.Seed(SoftDeleteTestOrder.Create("OTHERS"));

        using (var context = host.NewContext())
        {
            // The bare identifier, as the handlers that stamp a deletion themselves write it.
            SoftDeleteTestHost.Load(context, deleted)!.MarkDeleted(host.Clock.UtcNow, Member.Value.ToString());
            context.SaveChanges();

            await new EfAtomicUpdateExecutor(context).ExecuteAsync(
                AtomicUpdate.For<SoftDeleteTestOrder>(created).Set(order => order.ModifiedBy, Member.Value.ToString()));
        }

        using (var context = host.NewContext())
        {
            var scrubber = new AuditStampScrubber(context, new EfAtomicUpdateExecutor(context));

            (await scrubber.CountAsync<SoftDeleteTestOrder>(Member.Value)).Should().Be(2);
            (await scrubber.ScrubAsync<SoftDeleteTestOrder>(Member.Value)).Should().Be(2);
            (await scrubber.ScrubAsync<SoftDeleteTestOrder>(Member.Value)).Should().Be(0, "a second run finds nothing left");
            (await scrubber.CountAsync<SoftDeleteTestOrder>(Member.Value)).Should().Be(0);
        }

        using (var check = host.NewContext())
        {
            var rows = check.Set<SoftDeleteTestOrder>().IgnoreQueryFilters().AsNoTracking().ToList();

            var first = rows.Single(row => row.Id == created);
            first.CreatedBy.Should().BeNull("the debug-string form is found");
            first.ModifiedBy.Should().BeNull("the bare form is found");

            var second = rows.Single(row => row.Id == deleted);
            second.DeletedBy.Should().BeNull("a deleted row's stamp is the member's too, and it is found");
            second.IsDeleted.Should().BeTrue("only the stamp is cleared");
            second.CreatedBy.Should().Be(Other.ToString(), "a stamp naming somebody else is kept");
            second.ModifiedBy.Should().Be(Other.ToString());

            var third = rows.Single(row => row.Id == others);
            third.CreatedBy.Should().Be(Other.ToString());
        }
    }

    [Fact]
    public async Task A_tracked_copy_keeps_its_other_changes_and_cannot_write_the_old_stamp_back()
    {
        using var host = new SoftDeleteTestHost(currentUser: Member);
        var id = host.Seed(SoftDeleteTestOrder.Create("BEFORE"));

        host.CurrentUser.UserId = Other;

        using (var context = host.NewContext())
        {
            var tracked = SoftDeleteTestHost.Load(context, id)!;
            tracked.Rename("AFTER");

            var scrubber = new AuditStampScrubber(context, new EfAtomicUpdateExecutor(context));
            (await scrubber.ScrubAsync<SoftDeleteTestOrder>(Member.Value)).Should().Be(1);

            context.SaveChanges();
        }

        using var check = host.NewContext();
        var row = SoftDeleteTestHost.Load(check, id)!;

        row.Reference.Should().Be("AFTER", "the change the caller had staged on the row still saved");
        row.CreatedBy.Should().BeNull("the tracked copy did not write the old stamp back");
    }

    /// <summary>One order another member created, and one the member created.</summary>
    private static (SoftDeleteTestOrderId Theirs, SoftDeleteTestOrderId Mine) SeedOneEach(SoftDeleteTestHost host)
    {
        host.CurrentUser.UserId = Other;
        var theirs = host.Seed(SoftDeleteTestOrder.Create("THEIRS"));

        host.CurrentUser.UserId = Member;
        var mine = host.Seed(SoftDeleteTestOrder.Create("MINE"));

        return (theirs, mine);
    }

    /// <summary>
    /// What an erasure's save does, with the member acting: edits another member's row, removes the
    /// member's own, and adds one.
    /// </summary>
    private static void TouchAll(
        SoftDeleteTestHost host, IErasureContext erasure, SoftDeleteTestOrderId theirs, SoftDeleteTestOrderId mine)
    {
        host.CurrentUser.UserId = Member;

        using var context = host.NewContext(erasure);

        SoftDeleteTestHost.Load(context, theirs)!.Rename("THEIRS-EDITED");
        context.Remove(SoftDeleteTestHost.Load(context, mine)!);
        context.Add(SoftDeleteTestOrder.Create("NEW"));

        context.SaveChanges();
    }
}
