using Diaspora.Domain.Identity.Policies;
using Diaspora.Domain.Identity.Users;

namespace Diaspora.Application.Identity.Abstractions;

/// <summary>
/// The wrong passwords typed for email addresses that have no account (8 Dec 2026).
/// <para>
/// <b>Why sign-in counts them at all.</b> A refusal says how many tries are left, and a run of them
/// pauses signing in. If only real accounts counted down, an address that stayed at "4 attempts
/// left" would be one nobody registered, and the sign-in screen would tell anyone who asked.
/// Counting these too, with the same <see cref="UserSecurityProfile"/> arithmetic an account uses,
/// is what keeps an unknown address and a wrong password indistinguishable.
/// </para>
/// <para>
/// Nothing here protects an account, so the record need not be durable: it is held in memory and
/// lost on a restart. The only cost of that is an unknown address restarting its count after a
/// deploy, which says nothing about who is registered.
/// </para>
/// </summary>
public interface IUnknownAddressSignInAttempts
{
    /// <summary>
    /// The sign-in state of an address with no account: what an account's would be if every
    /// password tried for it had been wrong.
    /// </summary>
    UserSecurityProfile Current(string address, DateTimeOffset now);

    /// <summary>Records one more wrong password for the address, as an account would, and returns the result.</summary>
    UserSecurityProfile RecordFailure(string address, DateTimeOffset now, LockoutPolicy policy);
}
