using Diaspora.Platform.Services.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Diaspora.IntegrationTests.Common;

/// <summary>The same host with a clock a test can set back: a promotion starts and ends on a day of its own.</summary>
public sealed class PlacementWebApplicationFactory : CustomWebApplicationFactory
{
    public MovableClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.ConfigureWebHost(builder);

        builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<IClock>(Clock)));
    }
}

/// <summary>
/// The test classes about promotions somebody pays for, over one application and one database.
/// <para>
/// See <see cref="HousingCollection"/> for why collections exist here. They share a clock as well, which
/// <see cref="PlacementTestBase"/> puts back after each test.
/// </para>
/// </summary>
[CollectionDefinition(Name)]
public sealed class PlacementCollection : ICollectionFixture<PlacementWebApplicationFactory>
{
    public const string Name = "Placements";
}
