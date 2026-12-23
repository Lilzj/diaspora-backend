using Diaspora.Modules.Marketplace.Extensibility.Fraud;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// A host whose fraud check can be told to hold what is published, so that a test can have a listing that
/// staff still have to look at. Its own factory for the reason
/// <see cref="GrantRefusingWebApplicationFactory"/> gives.
/// </summary>
public sealed class ListingHoldingWebApplicationFactory : CustomWebApplicationFactory
{
    /// <summary>While true, every marketplace listing is held as it is published.</summary>
    public bool HoldsListings { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
            services.AddSingleton<IListingFraudSignalProvider>(new HoldingProvider(this)));
    }

    private sealed class HoldingProvider(ListingHoldingWebApplicationFactory factory) : IListingFraudSignalProvider
    {
        public string Source => "tests";

        public Task<IReadOnlyList<FraudSignal>> EvaluateAsync(
            FraudEvaluationContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FraudSignal>>(
                factory.HoldsListings
                    ?
                    [
                        new FraudSignal
                        {
                            Code = "tests.hold",
                            Severity = FraudSignalSeverity.Severe,
                            Explanation = "The test asked for it."
                        }
                    ]
                    : []);
    }
}
