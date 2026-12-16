using System.Collections.Concurrent;
using Diaspora.Domain.Identity.Verification;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Captures the one-time codes the tests need to redeem.
/// <para>
/// The alternative — parsing them out of the log — would couple the suite to a log format
/// and require the "write live codes to the log" development flag to be on. Substituting
/// the delivery port is the same thing a real SMS gateway substitution does.
/// </para>
/// </summary>
public sealed class CapturedOtpCodes
{
    private readonly ConcurrentDictionary<string, string> _codes = new(StringComparer.Ordinal);

    public void Record(string phoneNumber, OtpPurpose purpose, string code) =>
        _codes[Key(phoneNumber, purpose)] = code;

    public string LatestFor(string phoneNumber, OtpPurpose purpose = OtpPurpose.PhoneVerification) =>
        _codes.TryGetValue(Key(phoneNumber, purpose), out var code)
            ? code
            : throw new InvalidOperationException(
                $"No {purpose} code was delivered to {phoneNumber}.");

    public bool HasCodeFor(string phoneNumber, OtpPurpose purpose) =>
        _codes.ContainsKey(Key(phoneNumber, purpose));

    private readonly ConcurrentDictionary<string, byte> _refused = new(StringComparer.Ordinal);

    /// <summary>
    /// Makes every send to this number fail, as an SMS provider refusing it would, until
    /// <see cref="Accept"/>. For the account a failed first text leaves behind (16 Dec 2026).
    /// </summary>
    public void Refuse(string phoneNumber) => _refused[phoneNumber] = 0;

    public void Accept(string phoneNumber) => _refused.TryRemove(phoneNumber, out _);

    public bool IsRefused(string phoneNumber) => _refused.ContainsKey(phoneNumber);

    public void Clear() => _codes.Clear();

    private static string Key(string phoneNumber, OtpPurpose purpose) => $"{purpose}:{phoneNumber}";
}
