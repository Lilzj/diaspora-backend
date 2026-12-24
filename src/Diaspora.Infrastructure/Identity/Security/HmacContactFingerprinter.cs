using System.Security.Cryptography;
using System.Text;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Infrastructure.Identity.Options;
using Diaspora.SharedKernel.ValueObjects;
using Microsoft.Extensions.Options;

namespace Diaspora.Infrastructure.Identity.Security;

/// <summary>
/// <see cref="IContactFingerprinter"/> as an HMAC, like the one-time codes are stored (23 Dec 2026).
/// <para>
/// <b>With a key, because there are only so many phone numbers.</b> A plain digest of a number is found by trying all of
/// them, which takes minutes. With the key, somebody who has the table and not the key has nothing.
/// </para>
/// <para>
/// <b>What happens when the key changes.</b> The key is derived from <c>Identity:Jwt:SigningKey</c>, so there is no second
/// secret to keep. When that one is replaced, every fingerprint made before stops matching, and whoever it kept out can
/// come back. They cannot be made again, because what they were made from is gone. Nobody is refused wrongly, and the
/// rows still go on their day.
/// </para>
/// </summary>
public sealed class HmacContactFingerprinter : IContactFingerprinter
{
    private readonly byte[] _key;

    public HmacContactFingerprinter(IOptions<JwtOptions> jwtOptions)
    {
        ArgumentNullException.ThrowIfNull(jwtOptions);

        // For this purpose only: the same key as another feature would let one of them be tested against the other.
        _key = SHA256.HashData(Encoding.UTF8.GetBytes($"banned-contact-hmac:{jwtOptions.Value.SigningKey}"));
    }

    public string Of(EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        return Fingerprint(address.Value);
    }

    public string Of(PhoneNumber number)
    {
        ArgumentNullException.ThrowIfNull(number);

        return Fingerprint(number.Value);
    }

    private string Fingerprint(string value) =>
        Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(value)));
}
