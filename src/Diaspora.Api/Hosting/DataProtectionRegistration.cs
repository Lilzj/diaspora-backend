using Microsoft.AspNetCore.DataProtection;

namespace Diaspora.Api.Hosting;

/// <summary>
/// Where the keys that seal integration credentials live, so that a deploy does not lose them.
/// <para>
/// <b>The defect (found 20 Dec 2026).</b> The Integrations module seals every provider token with
/// ASP.NET Core Data Protection (<c>DataProtectionCredentialProtector</c>), and nothing told Data
/// Protection where to keep its key ring. In the container that meant
/// <c>/home/app/.aspnet/DataProtection-Keys</c>, which every deploy replaces — the start log has said
/// so as a warning on every release. Each deploy therefore minted new keys, and every token sealed
/// under the old ones stopped opening: a member's calendar connection would have died at the next
/// release. No member had connected an integration yet, so nothing was lost.
/// </para>
/// <para>
/// <b>The fix.</b> The key ring lives at <see cref="KeyRingPathKey"/>, which <c>fly.toml</c> points at the
/// persistent volume, and the application name is fixed, so the discriminator does not depend on the
/// content root. Without a path (local development, tests) Data Protection keeps its own default,
/// which is right for a machine that is not redeployed.
/// </para>
/// <para>
/// <b>Not done here:</b> encrypting the key ring at rest. The keys are written as plain XML on a
/// volume only this machine mounts, as they were written in the container before; protecting them
/// with a certificate needs a certificate held as a secret, which is the owner's to issue.
/// </para>
/// </summary>
public static class DataProtectionRegistration
{
    /// <summary>The configuration key naming the directory that holds the key ring.</summary>
    public const string KeyRingPathKey = "DataProtection:KeyRingPath";

    /// <summary>
    /// Fixed, so that a payload sealed by one release opens in the next whatever the content root.
    /// </summary>
    public const string ApplicationName = "Diaspora.Api";

    public static IServiceCollection AddDiasporaDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var dataProtection = services.AddDataProtection().SetApplicationName(ApplicationName);

        var keyRingPath = configuration[KeyRingPathKey];
        if (!string.IsNullOrWhiteSpace(keyRingPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
        }

        return services;
    }
}
