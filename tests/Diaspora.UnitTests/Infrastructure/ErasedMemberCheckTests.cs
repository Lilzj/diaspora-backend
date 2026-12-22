using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Services;
using Diaspora.Persistence.Identity;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Infrastructure;

/// <summary>
/// Whether a member has been erased, as the writers that must not write about them ask it — 21 Dec 2026.
/// Erased means the account says so, or that its deletion is due, which is all another scope can see of an
/// erasure in progress; the answer is remembered for the scope; and a member whose erasure began on the
/// scope is erased before the anonymised account is saved.
/// </summary>
public sealed class ErasedMemberCheckTests
{
    [Fact]
    public async Task An_erased_account_is_erased_and_nobody_else_is()
    {
        var erased = IdentityTestData.LimitedAccessUser();
        erased.Anonymize(IdentityPrivacy.TombstoneNumber(1), IdentityPrivacy.TombstoneName(), IdentityTestData.Now);

        var waiting = IdentityTestData.LimitedAccessUser();
        waiting.ScheduleDeletion(IdentityTestData.Now, TimeSpan.FromDays(30));

        var member = IdentityTestData.LimitedAccessUser();

        var check = new ErasedMemberCheck(
            Accounts(erased, waiting, member), new ErasureContext(), new FakeClock(IdentityTestData.Now));

        (await check.IsErasedAsync(erased.Id.Value)).Should().BeTrue();
        (await check.IsErasedAsync(waiting.Id.Value)).Should().BeFalse("a member waiting to be deleted can still sign in and take it back");
        (await check.IsErasedAsync(member.Id.Value)).Should().BeFalse();
        (await check.IsErasedAsync(Guid.NewGuid())).Should().BeFalse("an identifier that names nobody is not an erased member");
        (await check.IsErasedAsync(Guid.Empty)).Should().BeFalse();
    }

    /// <summary>
    /// The line is the date. Up to it the member can sign in and take the deletion back; from it on the
    /// sweep may already be erasing them, module by module, with the account itself still to come.
    /// </summary>
    [Fact]
    public async Task A_member_is_erased_to_every_scope_from_the_moment_the_deletion_is_due()
    {
        var wait = TimeSpan.FromDays(30);

        var member = IdentityTestData.LimitedAccessUser();
        member.ScheduleDeletion(IdentityTestData.Now, wait);

        var due = IdentityTestData.Now.Add(wait);

        async Task<bool> ErasedAt(DateTimeOffset when) =>
            await new ErasedMemberCheck(Accounts(member), new ErasureContext(), new FakeClock(when))
                .IsErasedAsync(member.Id.Value);

        (await ErasedAt(due.AddTicks(-1))).Should().BeFalse("they can still sign in and take it back");
        (await ErasedAt(due)).Should().BeTrue();
        (await ErasedAt(due.AddHours(2))).Should().BeTrue("the erasure is running, or about to");

        // Something was still unsettled: the sweep moves the date back, and they are waiting again.
        member.PostponeDeletion(due.AddDays(7));
        (await ErasedAt(due.AddHours(2))).Should().BeFalse();

        // They signed in: no date at all.
        member.CancelDeletion();
        (await ErasedAt(due.AddDays(30))).Should().BeFalse();
    }

    /// <summary>
    /// The save that anonymises the account clears the date with it, so no scope ever finds an erased
    /// member between the two answers.
    /// </summary>
    [Fact]
    public async Task An_erased_account_no_longer_has_a_date_and_is_still_erased()
    {
        var member = IdentityTestData.LimitedAccessUser();
        member.ScheduleDeletion(IdentityTestData.Now, TimeSpan.FromDays(30));
        member.Anonymize(
            IdentityPrivacy.TombstoneNumber(3), IdentityPrivacy.TombstoneName(), IdentityTestData.Now.AddDays(30));

        member.DeletionScheduledFor.Should().BeNull();

        (await new ErasedMemberCheck(Accounts(member), new ErasureContext(), new FakeClock(IdentityTestData.Now))
                .IsErasedAsync(member.Id.Value))
            .Should().BeTrue("anonymised is erased whatever the clock says");
    }

    [Fact]
    public async Task The_answer_is_remembered_for_the_scope()
    {
        var erased = IdentityTestData.LimitedAccessUser();
        erased.Anonymize(IdentityPrivacy.TombstoneNumber(2), IdentityPrivacy.TombstoneName(), IdentityTestData.Now);
        var member = IdentityTestData.LimitedAccessUser();

        var accounts = Accounts(erased, member);
        var check = new ErasedMemberCheck(accounts, new ErasureContext(), new FakeClock(IdentityTestData.Now));

        for (var asked = 0; asked < 3; asked++)
        {
            (await check.IsErasedAsync(erased.Id.Value)).Should().BeTrue();
            (await check.IsErasedAsync(member.Id.Value)).Should().BeFalse();
        }

        await accounts.ReceivedWithAnyArgs(2).GetByIdsIncludingErasedAsync(default!, default);

        // A scope of its own asks again: what is remembered is this scope's.
        var next = new ErasedMemberCheck(accounts, new ErasureContext(), new FakeClock(IdentityTestData.Now));
        (await next.IsErasedAsync(member.Id.Value)).Should().BeFalse();
        await accounts.ReceivedWithAnyArgs(3).GetByIdsIncludingErasedAsync(default!, default);
    }

    [Fact]
    public async Task A_member_whose_erasure_began_on_this_scope_is_erased_before_anything_is_saved()
    {
        var member = IdentityTestData.LimitedAccessUser();
        var accounts = Accounts(member);
        var erasure = new ErasureContext();
        var check = new ErasedMemberCheck(accounts, erasure, new FakeClock(IdentityTestData.Now));

        (await check.IsErasedAsync(member.Id.Value)).Should().BeFalse("the store still says so");

        erasure.Begin(member.Id.Value);

        (await check.IsErasedAsync(member.Id.Value)).Should().BeTrue(
            "an event handled inside the erasure's own save is about somebody who is already gone, whatever was remembered");

        await accounts.ReceivedWithAnyArgs(1).GetByIdsIncludingErasedAsync(default!, default);
    }

    private static IErasedAccounts Accounts(params User[] users)
    {
        var accounts = Substitute.For<IErasedAccounts>();

        accounts.GetByIdsIncludingErasedAsync(default!, default).ReturnsForAnyArgs(call =>
        {
            var asked = call.Arg<IReadOnlyCollection<UserId>>();

            return users.Where(user => asked.Contains(user.Id)).ToList();
        });

        return accounts;
    }
}
