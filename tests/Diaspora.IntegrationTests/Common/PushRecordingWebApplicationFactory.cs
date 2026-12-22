using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The same host with a push provider, as production has had since 7 October 2026, and a clock a test can
/// move.
/// <para>
/// <b>Every other host has no provider, so no push there gets as far as being held for a digest.</b> The
/// first question asked about a push is whether anything can carry it. Without a provider it is recorded as
/// unsupported, and what happens to one that waits was never tested.
/// </para>
/// </summary>
public sealed class PushRecordingWebApplicationFactory : CustomWebApplicationFactory
{
    public RecordedPushes Pushes { get; } = new();

    public MovableClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.ConfigureWebHost(builder);

        builder.ConfigureServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IPushNotificationSender>(Pushes));
            services.Replace(ServiceDescriptor.Singleton<IClock>(Clock));
        });
    }
}
