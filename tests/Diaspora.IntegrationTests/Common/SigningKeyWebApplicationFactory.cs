using Diaspora.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The same host on a signing key of its own, over a database a second host can open. That pair is
/// what replacing the key on a deployment amounts to: the same data, and the process restarted on a
/// new secret. BSEC-008.
/// <para>
/// <b>A second factory, not <c>WithWebHostBuilder</c>.</b> The base factory opens its in-memory
/// connection while it configures services, so a host derived from it configures a new connection,
/// and with it an empty database. The member signed in under the old key would not be there to
/// renew. A named shared-cache database, the arrangement <see cref="RealtimeWebApplicationFactory"/>
/// explains, is reachable by name from any connection in the process, so <see cref="Restarted"/>
/// opens this one.
/// </para>
/// <para>
/// The restarted host is built once, on first use, and stopped before this one, whose connection is
/// the one keeping the database alive.
/// </para>
/// </summary>
public sealed class SigningKeyWebApplicationFactory : CustomWebApplicationFactory
{
    /// <summary>The key <see cref="Restarted"/> signs with, and not the one this host signs with.</summary>
    public const string RotatedSigningKey = "diaspora-integration-test-rotated-signing-key-32-bytes-plus";

    private readonly string _signingKey;
    private readonly string _databaseName;
    private readonly Lock _restartedLock = new();

    private SqliteConnection? _keepAlive;
    private SigningKeyWebApplicationFactory? _restarted;

    public SigningKeyWebApplicationFactory()
        : this(TestSigningKey, $"signing-key-{Guid.NewGuid():N}")
    {
    }

    private SigningKeyWebApplicationFactory(string signingKey, string databaseName)
    {
        _signingKey = signingKey;
        _databaseName = databaseName;
    }

    /// <summary>
    /// This host's database under a host that signs with <see cref="RotatedSigningKey"/>: the
    /// deployment after its secret was replaced and its machine restarted.
    /// </summary>
    public SigningKeyWebApplicationFactory Restarted
    {
        get
        {
            lock (_restartedLock)
            {
                return _restarted ??= new SigningKeyWebApplicationFactory(RotatedSigningKey, _databaseName);
            }
        }
    }

    private string ConnectionString => $"Data Source={_databaseName};Mode=Memory;Cache=Shared";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.ConfigureWebHost(builder);

        // Layered after the base factory's configuration, so this key is the one the host reads.
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:Jwt:SigningKey"] = _signingKey
            }));

        builder.ConfigureServices(services =>
        {
            // Strips the base factory's single-connection registration, as the real-time factory does.
            RemoveDbContextRegistrations(services);

            // Held open and never queried. An in-memory SQLite database lives exactly as long as its
            // last connection.
            _keepAlive = new SqliteConnection(ConnectionString);
            _keepAlive.Open();

            services.AddDbContext<DiasporaDbContext>(options => options.UseSqlite(ConnectionString));
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SigningKeyWebApplicationFactory? restarted;

            lock (_restartedLock)
            {
                restarted = _restarted;
                _restarted = null;
            }

            restarted?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void CloseDatabase()
    {
        _keepAlive?.Dispose();
        _keepAlive = null;

        base.CloseDatabase();
    }
}
