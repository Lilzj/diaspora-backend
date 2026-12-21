using Diaspora.Operations.Health;
using Diaspora.Platform.Operations.Caching;
using Diaspora.Platform.Operations.Health;
using Diaspora.Platform.Operations.Resilience;
using Diaspora.Platform.Operations.Scalability;
using Diaspora.Platform.Operations.Search;
using Diaspora.Platform.Operations.Security;
using Diaspora.Platform.Operations.Workers;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Operations;

/// <summary>
/// The platform cache's health, read against the declared instance count (21 Dec 2026).
/// <para>
/// The check reported degraded whenever no shared cache store was registered. The platform ships none,
/// so production's readiness was amber on every probe — "1 of 10 module check(s) impaired", the one
/// being this — while the thing it warned about, replicas holding different entries, needs more than the
/// one instance production declares and runs. Nothing tested the contributor, so nothing noticed that its
/// shipped configuration could never pass.
/// </para>
/// </summary>
public sealed class OperationsHealthContributorTests
{
    [Fact]
    public async Task One_instance_served_from_process_memory_is_healthy()
    {
        var cache = await CacheCheckAsync(instances: 1, sharedStore: null, errors: 0);

        cache.State.Should().Be(PlatformHealthState.Healthy);
        cache.Description.Should().Contain("process memory");
        cache.Data!["instances"].Should().Be(1);
        cache.Data["distributedProvider"].Should().Be("(none)");
    }

    [Fact]
    public async Task Several_instances_without_a_shared_store_are_degraded()
    {
        var cache = await CacheCheckAsync(instances: 3, sharedStore: null, errors: 0);

        cache.State.Should().Be(PlatformHealthState.Degraded);
        cache.Description.Should().StartWith("3 instances are declared");
    }

    [Fact]
    public async Task Store_errors_degrade_the_cache_on_one_instance_too()
    {
        var cache = await CacheCheckAsync(instances: 1, sharedStore: null, errors: 2);

        cache.State.Should().Be(PlatformHealthState.Degraded);
        cache.Description.Should().Contain("returning errors");
    }

    [Fact]
    public async Task A_shared_store_is_healthy_on_several_instances()
    {
        var cache = await CacheCheckAsync(instances: 3, sharedStore: "redis", errors: 0);

        cache.State.Should().Be(PlatformHealthState.Healthy);
        cache.Description.Should().Be("The cache is answering.");
    }

    /// <summary>
    /// The configuration production runs: one instance, the memory store, no search provider, no
    /// workers in trouble, no open circuits and no secret problems. Every check passes, so readiness
    /// turns amber again only when something is actually wrong.
    /// </summary>
    [Fact]
    public async Task The_shipped_single_instance_platform_reports_every_check_healthy()
    {
        var results = await CheckAllAsync(instances: 1, sharedStore: null, errors: 0);

        results.Should().HaveCount(5);
        results.Should().OnlyContain(result => result.State == PlatformHealthState.Healthy);
    }

    private static async Task<ModuleHealthResult> CacheCheckAsync(int instances, string? sharedStore, long errors)
    {
        var results = await CheckAllAsync(instances, sharedStore, errors);

        return results.Single(result => result.Name == "platform.cache");
    }

    private static Task<IReadOnlyList<ModuleHealthResult>> CheckAllAsync(
        int instances, string? sharedStore, long errors)
    {
        var cache = Substitute.For<ICacheStatisticsProvider>();
        cache.Snapshot().Returns(new CacheStatistics(
            "memory",
            sharedStore,
            [new CacheNamespaceStatistics(
                "profiles", Hits: 8, Misses: 2, StaleServes: 0, Writes: 2, Invalidations: 0, Errors: errors)]));

        var workers = Substitute.For<IWorkerRegistry>();
        workers.All.Returns(Array.Empty<WorkerStatus>());

        var breakers = Substitute.For<ICircuitBreakerRegistry>();
        breakers.All.Returns(Array.Empty<CircuitBreakerState>());

        var search = Substitute.For<ISearchProvider>();
        search.Name.Returns("database");
        search.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(false));

        var secrets = Substitute.For<ISecretStore>();
        secrets.ValidateAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));
        secrets.DescribeAllAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<SecretDescriptor>>(Array.Empty<SecretDescriptor>()));

        var contributor = new OperationsHealthContributor(
            cache,
            workers,
            breakers,
            search,
            secrets,
            new FakeClock(),
            Options.Create(new DeploymentOptions { InstanceCount = instances }));

        return contributor.CheckAsync();
    }
}
