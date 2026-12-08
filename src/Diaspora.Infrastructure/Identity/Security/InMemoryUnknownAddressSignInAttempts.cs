using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Domain.Identity.Policies;
using Diaspora.Domain.Identity.Users;

namespace Diaspora.Infrastructure.Identity.Security;

/// <summary>
/// Holds the wrong passwords typed for addresses with no account, in this process's memory.
/// <para>
/// <b>Bounded, because anybody can fill it.</b> An address costs one entry, and a caller can type as
/// many as the sign-in rate limit lets them. At <see cref="Capacity"/> the entries whose run has been
/// forgotten go first, then the oldest. Losing one only restarts that address's count, the same
/// as a restart does.
/// </para>
/// <para>
/// Keyed by a hash of the normalised address rather than the address, so a process dump does not
/// hold a list of addresses somebody tried. Time comes from the caller's clock, not the system's, so
/// an entry is forgotten exactly when the domain says its run is.
/// </para>
/// <para>
/// One instance per process is correct here because the platform runs as one instance
/// (<c>DeploymentTopologyValidator</c>). A second would keep its own count, and an address would
/// count down at half speed — still the same speed whether or not it has an account.
/// </para>
/// </summary>
public sealed class InMemoryUnknownAddressSignInAttempts : IUnknownAddressSignInAttempts
{
    /// <summary>How many addresses are remembered at once.</summary>
    public const int Capacity = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Lock _writes = new();

    public UserSecurityProfile Current(string address, DateTimeOffset now) =>
        _entries.TryGetValue(KeyFor(address), out var entry) && entry.ForgetAt > now
            ? entry.Security
            : UserSecurityProfile.Initial(now);

    public UserSecurityProfile RecordFailure(string address, DateTimeOffset now, LockoutPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var key = KeyFor(address);

        // One lock for every address: the read and the write must not interleave with another
        // request for the same one, and sign-in is rate limited, so contention is negligible.
        lock (_writes)
        {
            var security = _entries.TryGetValue(key, out var entry) && entry.ForgetAt > now
                ? entry.Security.RecordFailedLogin(now, policy)
                : UserSecurityProfile.Initial(now).RecordFailedLogin(now, policy);

            if (!_entries.ContainsKey(key) && _entries.Count >= Capacity)
            {
                MakeRoom(now);
            }

            _entries[key] = new Entry(security, now.Add(policy.ForgetFailuresAfter));

            return security;
        }
    }

    /// <summary>Drops every forgotten entry, then, if that freed too little, the oldest tenth.</summary>
    private void MakeRoom(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
        {
            if (entry.ForgetAt <= now)
            {
                _entries.TryRemove(key, out _);
            }
        }

        if (_entries.Count < Capacity)
        {
            return;
        }

        var oldest = _entries
            .OrderBy(pair => pair.Value.ForgetAt)
            .Take(Math.Max(1, Capacity / 10))
            .Select(pair => pair.Key)
            .ToList();

        foreach (var key in oldest)
        {
            _entries.TryRemove(key, out _);
        }
    }

    private static string KeyFor(string address) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.Trim().ToLowerInvariant())));

    private sealed record Entry(UserSecurityProfile Security, DateTimeOffset ForgetAt);
}
