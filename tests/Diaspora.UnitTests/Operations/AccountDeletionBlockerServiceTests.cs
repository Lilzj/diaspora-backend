using Diaspora.Operations.Privacy;
using Diaspora.Platform.Operations.Privacy;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Operations;

/// <summary>
/// Asking every module what must be settled before a deletion — 21 Dec 2026. The erasure service
/// carries on past a module that fails; this does the opposite, because a check that failed is not a
/// check that found nothing.
/// </summary>
public sealed class AccountDeletionBlockerServiceTests
{
    private static readonly Guid Member = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Every_module_is_asked_and_everything_it_found_is_listed()
    {
        var wallet = new AccountDeletionBlocker("Financial", AccountDeletionBlockerKind.WalletBalance, "A wallet.");
        var employer = new AccountDeletionBlocker("Jobs", AccountDeletionBlockerKind.OwnsEmployerWithMembers, "An employer.");

        var found = await Service(new Provider("Jobs", employer), new Provider("Financial", wallet), new Provider("CommunityLife"))
            .FindAsync(Member);

        found.Should().Equal(wallet, employer);
    }

    [Fact]
    public async Task A_module_that_cannot_answer_blocks_the_deletion_rather_than_being_skipped()
    {
        var employer = new AccountDeletionBlocker("Jobs", AccountDeletionBlockerKind.OwnsEmployerWithMembers, "An employer.");

        var found = await Service(new Provider("Financial", failure: new TimeoutException("No database.")), new Provider("Jobs", employer))
            .FindAsync(Member);

        found.Should().HaveCount(2, "the module after the one that failed is still asked");

        var unavailable = found[0];
        unavailable.Module.Should().Be("Financial");
        unavailable.Kind.Should().Be(AccountDeletionBlockerKind.CheckUnavailable);
        unavailable.Description.Should().Contain("Try again in a few minutes");
        found[1].Should().Be(employer);
    }

    [Fact]
    public async Task With_no_module_able_to_block_nothing_blocks()
    {
        (await Service().FindAsync(Member)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_cancelled_request_is_not_mistaken_for_a_module_that_failed()
    {
        var act = () => Service(new Provider("Financial", failure: new OperationCanceledException())).FindAsync(Member);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static AccountDeletionBlockerService Service(params IAccountDeletionBlockerProvider[] providers) =>
        new(providers, NullLogger<AccountDeletionBlockerService>.Instance);

    private sealed class Provider(string module, params AccountDeletionBlocker[] found) : IAccountDeletionBlockerProvider
    {
        public Provider(string module, Exception failure)
            : this(module) => Failure = failure;

        private Exception? Failure { get; }

        public string Module => module;

        public Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
            Guid userId, CancellationToken cancellationToken = default) =>
            Failure is null
                ? Task.FromResult<IReadOnlyList<AccountDeletionBlocker>>(found)
                : Task.FromException<IReadOnlyList<AccountDeletionBlocker>>(Failure);
    }
}
