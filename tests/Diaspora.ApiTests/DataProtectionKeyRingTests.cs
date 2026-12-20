using System.Text.RegularExpressions;
using Diaspora.Api.Hosting;
using Diaspora.Modules.Integrations.Infrastructure.Security;
using Diaspora.Modules.Integrations.Options;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.ApiTests;

/// <summary>
/// A provider token sealed by one release opens in the next (20 Dec 2026).
/// <para>
/// Data Protection kept its key ring in the container's home directory, so every deploy minted new
/// keys and every stored integration token stopped opening. <see cref="DataProtectionRegistration"/>
/// keeps the ring where configuration says, and <c>fly.toml</c> says the persistent volume.
/// </para>
/// </summary>
public sealed class DataProtectionKeyRingTests : IDisposable
{
    private const string Token = "a provider refresh token";

    private readonly DirectoryInfo _keyRing = Directory.CreateTempSubdirectory("diaspora-keyring-");

    public void Dispose() => _keyRing.Delete(recursive: true);

    [Fact]
    public void A_credential_sealed_before_a_restart_opens_after_it()
    {
        string sealedToken;
        using (var before = Host(_keyRing.FullName))
        {
            sealedToken = Protector(before).Protect(Token);
        }

        // A new container: nothing in memory survives, only what is on the volume.
        using var after = Host(_keyRing.FullName);

        Protector(after).TryUnprotect(sealedToken, out var opened).Should().BeTrue(
            "the key that sealed it is on the volume the next release reads");
        opened.Should().Be(Token);
    }

    [Fact]
    public void The_key_ring_is_written_where_configuration_says()
    {
        using var host = Host(_keyRing.FullName);

        Protector(host).Protect(Token);

        _keyRing.GetFiles("key-*.xml").Should().NotBeEmpty(
            "a key ring kept anywhere else is the container's, and the next deploy replaces it");
    }

    [Fact]
    public void Fly_keeps_the_key_ring_on_the_mounted_volume()
    {
        var fly = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "fly.toml"));

        var keyRing = Regex.Match(fly, @"^\s*DataProtection__KeyRingPath\s*=\s*'([^']+)'", RegexOptions.Multiline);
        var volume = Regex.Match(
            fly,
            @"^\[\[mounts\]\][^\[]*?destination\s*=\s*'([^']+)'",
            RegexOptions.Multiline | RegexOptions.Singleline);

        keyRing.Success.Should().BeTrue(
            "without DataProtection__KeyRingPath the key ring is the container's, and a deploy loses it");
        volume.Success.Should().BeTrue("the key ring needs a volume to live on");
        keyRing.Groups[1].Value.Should().StartWith(
            volume.Groups[1].Value.TrimEnd('/') + "/",
            "only the mounted volume outlives a deploy");
    }

    private static ServiceProvider Host(string keyRingPath)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DataProtectionRegistration.KeyRingPathKey] = keyRingPath,
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDiasporaDataProtection(configuration);
        return services.BuildServiceProvider();
    }

    private static DataProtectionCredentialProtector Protector(IServiceProvider host) =>
        new(
            host.GetRequiredService<IDataProtectionProvider>(),
            Options.Create(new IntegrationsOptions()),
            NullLogger<DataProtectionCredentialProtector>.Instance);

    private static DirectoryInfo RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "fly.toml")))
        {
            directory = directory.Parent;
        }

        return directory ?? throw new InvalidOperationException("No fly.toml above the test output.");
    }
}
