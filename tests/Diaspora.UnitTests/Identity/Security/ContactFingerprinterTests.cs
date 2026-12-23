using System.Security.Cryptography;
using System.Text;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Infrastructure.Identity.Options;
using Diaspora.Infrastructure.Identity.Security;
using Diaspora.SharedKernel.ValueObjects;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.UnitTests.Identity.Security;

/// <summary>
/// The code that is kept of an address or a number nobody may open an account with for now (23 Dec 2026). It has to be
/// the same every time, for every spelling, and lead nowhere for whoever has the table.
/// </summary>
public sealed class ContactFingerprinterTests
{
    private const string Address = "ama.mensah@example.com";
    private const string Number = "+447700900123";

    private static readonly HmacContactFingerprinter Fingerprints = With("the signing key of this platform");

    [Theory]
    [InlineData("AMA.Mensah@Example.com")]
    [InlineData("  ama.mensah@example.com ")]
    public void An_address_has_one_code_however_it_is_typed(string typed) =>
        Fingerprints.Of(EmailAddress.Create(typed)).Should().Be(Fingerprints.Of(EmailAddress.Create(Address)));

    [Theory]
    [InlineData("+44 7700 900123")]
    [InlineData(" +44-7700-900-123")]
    public void A_number_has_one_code_however_it_is_typed(string typed) =>
        Fingerprints.Of(PhoneNumber.Create(typed)).Should().Be(Fingerprints.Of(PhoneNumber.Create(Number)));

    [Fact]
    public void Another_address_or_number_has_another_code()
    {
        Fingerprints.Of(EmailAddress.Create("kofi@example.com"))
            .Should().NotBe(Fingerprints.Of(EmailAddress.Create(Address)));
        Fingerprints.Of(PhoneNumber.Create("+447700900124"))
            .Should().NotBe(Fingerprints.Of(PhoneNumber.Create(Number)));
    }

    /// <summary>
    /// Every phone number there is can be tried in minutes. Without the key none of them leads to the code, and with
    /// another key the same one has another code, which is why the codes from before stop matching when it changes.
    /// </summary>
    [Fact]
    public void Nobody_finds_the_number_by_trying_them_all_without_the_key()
    {
        var code = Fingerprints.Of(PhoneNumber.Create(Number));

        code.Should().HaveLength(BannedContact.FingerprintLength).And.MatchRegex("^[0-9A-F]+$");
        code.Should().NotBe(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Number))));
        With("the signing key that came after it").Of(PhoneNumber.Create(Number)).Should().NotBe(code);
    }

    private static HmacContactFingerprinter With(string signingKey) =>
        new(Options.Create(new JwtOptions { SigningKey = signingKey }));
}
