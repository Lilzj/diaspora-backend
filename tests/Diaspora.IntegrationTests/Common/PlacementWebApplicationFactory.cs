using Diaspora.Contracts.Financial.V1.Payments;
using Diaspora.Modules.Financial.Extensibility.Fraud;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using Diaspora.Payments.Stripe;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The same host with a clock a test can set back, because a promotion starts and ends on a day of its own, and with a
/// provider that can have done something with the money for it already.
/// </summary>
public sealed class PlacementWebApplicationFactory : CustomWebApplicationFactory
{
    /// <summary>What a report in Stripe's own words is signed with here.</summary>
    public const string StripeSecret = "whsec_only_for_these_tests";

    public MovableClock Clock { get; } = new();

    public PlacementPaymentGateway Provider { get; } = new();

    public PlacementFraudAssessor Fraud { get; } = new();

    public SoldMeanwhileSource SoldMeanwhile { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.ConfigureWebHost(builder);

        // A deposit is the one payment that can be taken in part. See RefundTests.
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Financial:EnableDeposits"] = "true" }));

        builder.ConfigureServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IClock>(Clock));
            services.Remove(services.Single(service =>
                service.ServiceType == typeof(IPaymentGateway)
                && service.ImplementationType == typeof(SimulatedPaymentGateway)));
            services.AddSingleton<IPaymentGateway>(Provider);
            services.AddSingleton<IFraudAssessor>(Fraud);
            services.AddSingleton<IPayableSubjectSource>(SoldMeanwhile);

            // Every provider has words of its own, and the ones that production hears are tried on the whole way through.
            services.Configure<StripeOptions>(options => options.WebhookSecret = StripeSecret);
            services.AddSingleton<IPaymentWebhookProcessor, StripePaymentWebhookProcessor>();
        });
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
