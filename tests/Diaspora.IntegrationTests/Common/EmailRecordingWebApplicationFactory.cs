using Diaspora.Email;
using Diaspora.Modules.Notifications.Application.Delivery;
using Diaspora.Modules.Notifications.Extensibility.Addressing;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The same host with email as production has it, and a clock a test can move.
/// <para>
/// <b>No other host sends an email about a notice.</b> Without a provider it is recorded as unsupported before
/// anybody asks whether the member wants it, so a rule whose email reaches nobody looks the same there as one
/// that works.
/// </para>
/// <para>
/// <b>Production registers two things, and so does this.</b> The second finds a member's address. With the
/// provider alone every email is written and then has nowhere to go.
/// </para>
/// </summary>
public sealed class EmailRecordingWebApplicationFactory : CustomWebApplicationFactory
{
    public RecordedEmails Emails { get; } = new();

    public MovableClock Clock { get; } = new();

    /// <summary>Everything published so far becomes notices, and whatever of them is due is sent.</summary>
    public async Task DeliverAsync()
    {
        await this.DrainOutboxAsync();

        using var scope = Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>().RunAsync(batchSize: 500);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.ConfigureWebHost(builder);

        builder.ConfigureServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IEmailSender>(Emails));
            services.Replace(ServiceDescriptor.Scoped<IRecipientAddressResolver, IdentityRecipientAddressResolver>());
            services.Replace(ServiceDescriptor.Singleton<IClock>(Clock));
        });
    }
}
