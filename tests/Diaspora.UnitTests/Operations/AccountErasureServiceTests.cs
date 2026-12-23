using Diaspora.Application.Identity.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Operations.Privacy;
using Diaspora.Persistence;
using Diaspora.Persistence.Identity;
using Diaspora.Platform.Modules;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Operations;

/// <summary>
/// The order an erasure runs in, and the switch it throws — 21 Dec 2026.
/// <para>
/// Providers run by stage: content, then stored files, then the account. Before stages the rule was
/// "Identity last, everything else alphabetical", which put Media ahead of Notifications, Providers,
/// Recommendations and Trust — the files gone before the modules that still had to find them. An erasure
/// also turns the scope's erasure context on before the first provider, and leaves it on for the
/// caller's save; a preview turns nothing on.
/// </para>
/// <para>
/// <b>A provider that loses a race is asked again (22 Dec 2026)</b>, up to three times in all, because the
/// sweep anonymises the account whatever the module answered and nobody else would ask. Nothing else is
/// asked twice: not a provider that failed for any other reason, and not a preview.
/// </para>
/// </summary>
public sealed class AccountErasureServiceTests
{
    private static readonly Guid Member = Guid.Parse("5d0c0b67-8f43-4c31-a8a2-6a0f3e5d9b21");

    [Fact]
    public async Task Content_runs_first_then_media_then_identity()
    {
        var ran = new List<string>();

        await Service(
                new ErasureContext(),
                new Provider("Zebra", ran),
                new StagedProvider("Aardvark", ran, ErasureStage.Media),
                new StagedProvider("Identity", ran, ErasureStage.Identity),
                new Provider("Mango", ran))
            .EraseAsync(Member);

        ran.Should().Equal("Mango", "Zebra", "Aardvark", "Identity");
    }

    [Fact]
    public async Task A_provider_that_declares_nothing_is_content()
    {
        var ran = new List<string>();
        var silent = new Provider("Zebra", ran);

        ((IDataErasureProvider)silent).Stage.Should().Be(ErasureStage.Content);

        await Service(new ErasureContext(), new StagedProvider("Aardvark", ran, ErasureStage.Media), silent)
            .EraseAsync(Member);

        ran.Should().Equal(["Zebra", "Aardvark"], "a provider that says nothing runs with the content, before the files");
    }

    [Fact]
    public async Task Identity_is_still_last_even_when_it_declares_nothing()
    {
        var ran = new List<string>();

        await Service(
                new ErasureContext(),
                new Provider("Identity", ran),
                new Provider("Zebra", ran),
                new StagedProvider("Aardvark", ran, ErasureStage.Media))
            .PreviewAsync(Member);

        ran.Should().Equal("Zebra", "Aardvark", "Identity");
    }

    [Fact]
    public void The_identity_provider_declares_the_identity_stage()
    {
        using var context = new DiasporaDbContext(
            new DbContextOptionsBuilder<DiasporaDbContext>().UseSqlite("DataSource=:memory:").Options);

        IDataErasureProvider provider = new IdentityDataErasureProvider(
            context,
            new PolicyErasureRetention(new OperationalPolicyCatalog([])),
            new ErasureContext(),
            Substitute.For<IContactFingerprinter>(),
            new FakeClock());

        provider.Stage.Should().Be(ErasureStage.Identity);
    }

    [Fact]
    public async Task An_erasure_switches_the_scope_to_erasing_before_the_first_provider_and_leaves_it_on()
    {
        var erasure = new ErasureContext();
        var seen = new List<bool>();

        await Service(erasure, new Provider("Content", [], observe: () => seen.Add(erasure.IsErasing(Member))))
            .EraseAsync(Member);

        seen.Should().Equal([true], "the first provider's own saves already stamp nobody");
        erasure.IsActive.Should().BeTrue("the caller's save after the service returns must stamp nobody too");
        erasure.IsErasing(Member).Should().BeTrue();
    }

    [Fact]
    public async Task A_preview_switches_nothing()
    {
        var erasure = new ErasureContext();

        await Service(erasure, new Provider("Content", [])).PreviewAsync(Member);

        erasure.IsActive.Should().BeFalse();
    }

    /// <summary>
    /// The same erasure once more, for an account that is gone (23 Dec 2026). Every module can tell the three apart: the
    /// first time, a later time while somebody could still complain, and the time after that.
    /// </summary>
    [Fact]
    public async Task A_module_is_told_that_an_account_is_gone_through_again_and_whether_the_twelve_months_are_over()
    {
        (await SeenAsync(service => service.EraseAsync(Member))).Should().Be((true, false, false));
        (await SeenAsync(service => service.EraseAgainAsync(Member, complaintsPeriodOver: false)))
            .Should().Be((true, true, false));
        (await SeenAsync(service => service.EraseAgainAsync(Member, complaintsPeriodOver: true)))
            .Should().Be((true, true, true));

        static async Task<(bool Erasing, bool Again, bool PeriodOver)> SeenAsync(
            Func<AccountErasureService, Task<AccountErasureReceipt>> run)
        {
            var erasure = new ErasureContext();
            (bool, bool, bool) seen = default;

            var receipt = await run(Service(erasure, new Provider("Content", [], observe: () =>
                seen = (erasure.IsErasing(Member), erasure.IsErasingAgain(Member), erasure.IsComplaintsPeriodOver(Member)))));

            receipt.IsPreview.Should().BeFalse();

            return seen;
        }
    }

    [Fact]
    public async Task A_provider_that_loses_a_race_once_is_asked_again_and_succeeds()
    {
        var ran = new List<string>();
        var racing = new FailingProvider("Events", ran, failures: 1, () => new ConcurrencyConflictException());

        var receipt = await Service(new ErasureContext(), racing, new Provider("Zebra", ran)).EraseAsync(Member);

        ran.Should().Equal("Events", "Events", "Zebra");
        receipt.Failures.Should().BeEmpty();
        receipt.IsComplete.Should().BeTrue();
        receipt.Results.Should().ContainSingle(
            "the attempt that lost the race reported nothing, and the one that finished reported once")
            .Which.RecordsAffected.Should().Be(1);
    }

    [Fact]
    public async Task A_provider_that_loses_every_race_is_reported_failed_after_three_attempts_and_the_rest_go_on()
    {
        var ran = new List<string>();
        var racing = new FailingProvider("Events", ran, failures: int.MaxValue, () => new ConcurrencyConflictException());

        var receipt = await Service(new ErasureContext(), racing, new Provider("Zebra", ran)).EraseAsync(Member);

        AccountErasureService.AttemptsPerProvider.Should().Be(3);
        ran.Should().Equal("Events", "Events", "Events", "Zebra");
        receipt.Failures.Should().Equal("Events");
        receipt.Results.Should().BeEmpty();
    }

    [Fact]
    public async Task Any_other_failure_is_reported_at_once()
    {
        var ran = new List<string>();
        var broken = new FailingProvider("Events", ran, failures: 1, () => new InvalidOperationException("Broken."));
        var duplicate = new FailingProvider("Guides", ran, failures: 1, () => new DuplicateRecordException());

        var receipt = await Service(new ErasureContext(), broken, duplicate).EraseAsync(Member);

        ran.Should().Equal(["Events", "Guides"], "asked twice, neither would do anything but fail twice");
        receipt.Failures.Should().Equal("Events", "Guides");
    }

    [Fact]
    public async Task A_preview_is_not_asked_again()
    {
        var ran = new List<string>();
        var racing = new FailingProvider("Events", ran, failures: 1, () => new ConcurrencyConflictException());

        var receipt = await Service(new ErasureContext(), racing).PreviewAsync(Member);

        ran.Should().Equal("Events");
        receipt.Failures.Should().Equal("Events");
    }

    private static AccountErasureService Service(IErasureContext erasure, params IDataErasureProvider[] providers) =>
        new(new ModuleRegistry(), providers, erasure, new FakeClock(), NullLogger<AccountErasureService>.Instance);

    /// <summary>
    /// A provider that records when it ran and declares no stage, so it gets the interface's default — what
    /// every provider written before stages gets.
    /// </summary>
    private class Provider(string module, List<string> ran, Action? observe = null) : IDataErasureProvider
    {
        public string Module => module;

        public Task<IReadOnlyList<ErasureResult>> PreviewAsync(Guid userId, CancellationToken cancellationToken = default) =>
            RunAsync();

        public Task<IReadOnlyList<ErasureResult>> EraseAsync(Guid userId, CancellationToken cancellationToken = default) =>
            RunAsync();

        private Task<IReadOnlyList<ErasureResult>> RunAsync()
        {
            ran.Add(module);
            observe?.Invoke();

            return Task.FromResult<IReadOnlyList<ErasureResult>>([]);
        }
    }

    /// <summary>
    /// A provider that fails the first <paramref name="failures"/> times it is asked, and then reports one
    /// data set.
    /// </summary>
    private sealed class FailingProvider(string module, List<string> ran, int failures, Func<Exception> failure)
        : IDataErasureProvider
    {
        private int _left = failures;

        public string Module => module;

        public Task<IReadOnlyList<ErasureResult>> PreviewAsync(Guid userId, CancellationToken cancellationToken = default) =>
            RunAsync();

        public Task<IReadOnlyList<ErasureResult>> EraseAsync(Guid userId, CancellationToken cancellationToken = default) =>
            RunAsync();

        private Task<IReadOnlyList<ErasureResult>> RunAsync()
        {
            ran.Add(module);

            return _left-- > 0
                ? Task.FromException<IReadOnlyList<ErasureResult>>(failure())
                : Task.FromResult<IReadOnlyList<ErasureResult>>(
                    [new ErasureResult(module, "events", ErasureOutcome.Deleted, 1)]);
        }
    }

    /// <summary>The same provider, declaring a stage as Media and Identity do.</summary>
    private sealed class StagedProvider(string module, List<string> ran, ErasureStage stage)
        : Provider(module, ran), IDataErasureProvider
    {
        public ErasureStage Stage => stage;
    }
}
