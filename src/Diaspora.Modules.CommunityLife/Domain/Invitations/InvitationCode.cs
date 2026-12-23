using System.Security.Cryptography;
using System.Text;

namespace Diaspora.Modules.CommunityLife.Domain.Invitations;

/// <summary>
/// The secret in an invitation link.
/// <para>
/// <b>Whoever holds it can open the invitation, so only its hash is ever stored</b>, and nobody who reads the
/// database can use what they find. The hash is a plain SHA-256: it has to be the same every time to look a
/// link up by, and 128 random bits leave nothing for a slow hash to defend.
/// </para>
/// <para>
/// <b>Digits and the letters a to f, and nothing else.</b> A link is pasted into chats, and some leave a
/// closing <c>-</c> or <c>_</c> off the end of an address.
/// </para>
/// </summary>
public sealed class InvitationCode
{
    private const int Bytes = 16;

    /// <summary>How long a code is, written out.</summary>
    public const int Length = Bytes * 2;

    /// <summary>How long its hash is, written out.</summary>
    public const int HashLength = SHA256.HashSizeInBytes * 2;

    private InvitationCode(string value)
    {
        Value = value;
        Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
    }

    /// <summary>What goes into the link. Answered once, when the link is made, and never stored.</summary>
    public string Value { get; }

    /// <summary>What is stored, and looked up by.</summary>
    public string Hash { get; }

    public static InvitationCode Generate() =>
        new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(Bytes)));

    /// <summary>The code somebody presented, or null when it cannot be one.</summary>
    public static InvitationCode? TryParse(string? presented)
    {
        var code = presented?.Trim().ToLowerInvariant();

        return code is { Length: Length } && code.All(char.IsAsciiHexDigitLower)
            ? new InvitationCode(code)
            : null;
    }

    /// <summary>Not the code: whatever writes this down is a log.</summary>
    public override string ToString() => nameof(InvitationCode);
}
