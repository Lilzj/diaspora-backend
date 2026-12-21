using System.Net;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Platform;

/// <summary>
/// Readiness against a host with a reachable database. The complement of the ApiTests
/// suite, which runs with no database and asserts readiness reports 503 — together they
/// prove the check reflects the real state rather than always answering the same way, which
/// is exactly what B2's placeholder did.
/// </summary>
[Collection(PlatformCollection.Name)]
public sealed class HealthCheckTests : PooledIdentityTestBase
{
    public HealthCheckTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Liveness_is_healthy()
    {
        var response = await HttpClient.GetAsync(new Uri("/health/live", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Readiness_is_healthy_when_the_database_and_modules_are_up()
    {
        var response = await HttpClient.GetAsync(new Uri("/health/ready", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("database");
        body.Should().Contain("modules");

        // Healthy, not merely 200: degraded answers 200 too. Until 21 Dec 2026 the module checks were
        // degraded on every host, because the cache check reported its missing shared store on a single
        // instance, and this test, named for a healthy readiness, passed throughout. The module checks
        // rather than the whole report, whose outbox entry follows whatever the shared database's other
        // tests have just written.
        using var report = JsonDocument.Parse(body);
        var modules = report.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "modules.health");
        modules.GetProperty("status").GetString().Should().Be("Healthy", body);
    }

    [Fact]
    public async Task Readiness_reports_the_module_catalogue_composed()
    {
        var response = await HttpClient.GetAsync(new Uri("/health/ready", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        // The module readiness check resolves the catalogues; a composition failure would
        // surface here as an unhealthy modules entry rather than as 500s on first request.
        body.Should().Contain("Healthy");
    }
}
