using System.Text.RegularExpressions;

namespace Diaspora.Modules.Financial.Domain.Withdrawals;

/// <summary>
/// What a payout destination is called, wherever a person reads it (22 Dec 2026, PR 6).
/// <para>
/// <b>One place, because the rules have to agree.</b> <see cref="For"/> writes a label, and
/// <see cref="WithoutThePerson"/> says what is left of one when it must not name anybody: in the ledger, which
/// can never be corrected, and on a withdrawal whose owner has been erased. <see cref="WithoutTheAddress"/> does
/// the same for what a provider answered about it.
/// </para>
/// </summary>
public static partial class DestinationLabels
{
    private const string Dots = "••••";

    /// <summary>
    /// The label a member reads, produced here rather than accepted from a client.
    /// <para>
    /// <b>An email address is shown whole, and it was masked at first.</b> The reason for masking
    /// — a payout list is read over somebody's shoulder — is real, and it is outweighed. This is
    /// the only place a member can check that the address their money is about to be sent to is the
    /// one they meant: <c>sb•••@business.example.com</c> confirms nothing, and
    /// a mistyped address sends a payout to whoever owns it. Somebody reading an email over a
    /// shoulder is a smaller harm than a member unable to catch their own typo before confirming a
    /// withdrawal.
    /// </para>
    /// <para>
    /// A phone number or an opaque provider id keeps its tail instead: those are recognised by their
    /// last digits, and nobody proof-reads one character by character.
    /// </para>
    /// </summary>
    public static string For(string provider, string identity)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(identity);

        var name = NameOf(provider);

        if (identity.Contains('@', StringComparison.Ordinal))
        {
            return $"{name} {identity}";
        }

        var tail = identity.Length <= 4 ? identity : identity[^4..];

        return $"{name} {Dots}{tail}";
    }

    /// <summary>
    /// The same destination with nothing in it that says whose it is.
    /// <para>
    /// <b>One name and a masked ending stay as they are</b> ("Barclays ••••4417"): they say which account, not
    /// whose. An address goes and leaves the provider in front of it. Anything else may be words the member typed,
    /// so it is written afresh from who paid it out, keeping a masked ending where there is one.
    /// </para>
    /// <para>Asked of its own answer it changes nothing, which is what lets an erasure run twice.</para>
    /// </summary>
    public static string WithoutThePerson(string label, string? provider)
    {
        ArgumentNullException.ThrowIfNull(label);

        var plain = Address().Replace(label.Trim(), "account");

        if (NamesNobody().IsMatch(plain))
        {
            return plain;
        }

        var ending = MaskedEnding().Match(plain);

        return ending.Success
            ? $"{NameOf(provider)} {ending.Value}"
            : $"{NameOf(provider)} account";
    }

    /// <summary>
    /// What a provider answered about a payout, without the address or the account it was asked to pay.
    /// <para>
    /// A refusal is the provider's own sentence, and it can quote what it was sent. That part becomes "account",
    /// and the rest is left as it is: why the money did not go out belongs to the record.
    /// </para>
    /// <para>Asked of its own answer it changes nothing, as above.</para>
    /// </summary>
    public static string WithoutTheAddress(string words)
    {
        ArgumentNullException.ThrowIfNull(words);

        return WhereItWasSent().Replace(words, "account");
    }

    private static string NameOf(string? provider) =>
        string.IsNullOrWhiteSpace(provider)
            ? "Payout"
            : char.ToUpperInvariant(provider.Trim()[0]) + provider.Trim()[1..];

    /// <summary>One word, then "account" or a masked ending: the shapes this platform writes.</summary>
    [GeneratedRegex(@"^\S+ (?:account|•{2,}\S{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex NamesNobody();

    [GeneratedRegex(@"•{2,}\S{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex MaskedEnding();

    [GeneratedRegex(@"\S*@\S*", RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    /// <summary>
    /// The shapes a destination is sent to a provider in: an email address, a phone or account number, or the
    /// provider's own identifier for an account. A number inside a longer reference is not one, and neither is an
    /// amount written with its decimals.
    /// </summary>
    [GeneratedRegex(
        @"\S*@\S*|(?<![\w-])(?:\+?\d{6,}|[2-9A-HJ-NP-Z]{13}|acct_\w+)(?![\w-]|\.\d)",
        RegexOptions.CultureInvariant)]
    private static partial Regex WhereItWasSent();
}
