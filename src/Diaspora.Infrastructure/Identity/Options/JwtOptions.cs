using System.ComponentModel.DataAnnotations;

namespace Diaspora.Infrastructure.Identity.Options;

/// <summary>
/// Signing and validation parameters for access tokens.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Identity:Jwt";

    [Required]
    public string Issuer { get; set; } = "https://identity.diaspora.app";

    [Required]
    public string Audience { get; set; } = "https://api.diaspora.app";

    /// <summary>
    /// HMAC signing key. Must come from a secret store in any deployed environment —
    /// the startup validator refuses to run outside Development without one.
    /// <para>
    /// In Development a blank value is replaced by <see cref="DevelopmentSigningKey"/> by
    /// <see cref="JwtDevelopmentSigningKeyResolver"/>, so every consumer — the access token
    /// issuer, the service token issuer, the bearer validator, the OTP code generator and the
    /// email verification and email-change links — reads one resolved value. Nothing else may
    /// substitute a fallback.
    /// </para>
    /// <para>
    /// <b>Replacing it signs nobody out (BSEC-008, measured 1 December 2026).</b> A host
    /// restarted on a new key refuses every access token the old one signed, and the client
    /// answers that 401 by redeeming its refresh token — a random value stored as a hash, which
    /// owes nothing to this key — so every session goes on. <c>SigningKeyRotationTests</c> proves
    /// the server's part on two hosts over one database.
    /// </para>
    /// <para>
    /// What a rotation does end is everything else this key signed: email verification links,
    /// email-change links and one-time codes issued before it, which a member then asks for
    /// again. Each is pinned by a unit test that redeems under another key:
    /// <c>A_link_signed_under_another_key_is_refused</c> in <c>EmailVerificationTests</c> and
    /// <c>EmailChangeTests</c>, and <c>The_hash_is_keyed_so_a_leaked_table_cannot_be_enumerated</c>
    /// in <c>OtpCodeGeneratorTests</c>.
    /// </para>
    /// <para>
    /// <b>No second key is accepted, and that is deliberate.</b> The audit asked for multi-key
    /// validation so a rotation would not sign members out. It does not, so a second key has
    /// nothing to buy, and the rotation BSEC-008 needs is of a key that may have been seen, which
    /// must stop working the moment its replacement starts. A grace window would keep it alive.
    /// The procedure is in <c>fly.toml</c>, beside the other secrets.
    /// </para>
    /// </summary>
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>
    /// The signing key a Development host uses when configuration supplies none, so a fresh
    /// clone runs without a secret store.
    /// <para>
    /// <b>It lives here rather than in the API layer because both halves of the feature need
    /// it.</b> While it lived beside the bearer configurator only the validating half could
    /// see it, and the issuing half — which lives in this assembly and cannot reference the
    /// API — threw on the empty string instead.
    /// </para>
    /// <para>
    /// It is not a secret and must never be treated as one: it is committed, identical on
    /// every machine, and refused outside Development by <see cref="JwtOptionsValidator"/>.
    /// </para>
    /// </summary>
    public const string DevelopmentSigningKey =
        "diaspora-development-signing-key-not-for-any-deployed-environment";

    /// <summary>
    /// Minimum key length in bytes. 32 is the floor for HMAC-SHA256; a shorter key
    /// weakens the signature regardless of how random it looks.
    /// </summary>
    public const int MinimumSigningKeyBytes = 32;

    /// <summary>
    /// Access token lifetime. Deliberately short: the token carries a permissions
    /// snapshot, and the window during which that snapshot can be stale is exactly
    /// this value.
    /// </summary>
    [Range(1, 60)]
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>
    /// Tolerance for clock drift between the issuing and validating hosts. Kept small;
    /// the default five minutes materially extends the life of an expired token.
    /// </summary>
    [Range(0, 300)]
    public int ClockSkewSeconds { get; set; } = 30;

    /// <summary>
    /// Whether to embed the feature-gate snapshot in the token. Off by default — it is
    /// available from <c>GET /access/features</c> and would otherwise ride on every request.
    /// </summary>
    public bool IncludeFeatureClaims { get; set; }

    /// <summary>
    /// Whether this host accepts a service token at all. Off unless a deployment turns it on, and
    /// no deployment does (BSEC-013, 1 December 2026).
    /// <para>
    /// <b>A service token is the one principal that skips every live-state check</b>: no session,
    /// no account, no security stamp. It is signed with <see cref="SigningKey"/>, the key a
    /// member's token is signed with, so whoever holds that key could mint one holding any
    /// permission. Every deployment applies trust decisions in process
    /// (<c>Trust:Decisions:Mode</c> is <c>Loopback</c> by default), which needs no token, so
    /// nothing legitimate presents one, and accepting them was surface for that forgery alone.
    /// </para>
    /// <para>
    /// <b>Turn it on only on the host that serves <c>/api/v1/trust/decisions</c> to a Trust engine
    /// delivering over HTTP</b> (<c>Trust:Decisions:Mode = Http</c>). Doing so reopens what
    /// BSEC-013 closed, until service tokens are signed with a key of their own.
    /// </para>
    /// </summary>
    public bool AcceptServiceTokens { get; set; }
}
