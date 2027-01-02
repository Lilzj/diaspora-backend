using System.Globalization;
using Diaspora.Application.Abstractions;
using Diaspora.Application.Identity.Commands.StepUp;
using Diaspora.Application.Identity.Validation;
using Diaspora.Domain.Identity.Verification;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Validation;

public class IdentityMessageCatalogTests
{
    [Fact]
    public void Every_supported_language_covers_every_key()
    {
        // A gap here would silently fall back to English for one message in an otherwise
        // translated flow, which reads as a bug to the member.
        var keys = typeof(IdentityMessageKeys)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        keys.Should().NotBeEmpty();

        foreach (var language in IdentityMessageCatalog.SupportedLanguages)
        {
            foreach (var key in keys)
            {
                IdentityMessageCatalog.Resolve(key, language)
                    .Should().NotBe(key, $"'{key}' is missing a translation for '{language}'");
            }
        }
    }

    /// <summary>The characters a text may have and still be one message of 160. Any other makes it 70.</summary>
    private const string Cheap =
        "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?"
        + "¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";

    public static TheoryData<OtpPurpose, string> EveryCode()
    {
        var codes = new TheoryData<OtpPurpose, string>();

        foreach (var purpose in Enum.GetValues<OtpPurpose>())
        {
            foreach (var language in IdentityMessageCatalog.SupportedLanguages)
            {
                codes.Add(purpose, language);
            }
        }

        return codes;
    }

    /// <summary>
    /// A code's text says what it is for, and costs no more than it did: one message in English and French,
    /// two in Portuguese and Arabic, whose letters make every message shorter.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryCode))]
    public void A_codes_text_says_what_it_is_for_and_stays_short(OtpPurpose purpose, string language)
    {
        var act = IdentityMessageCatalog.Resolve(IdentityMessageKeys.OtpActFor(purpose), language);
        var text = string.Format(
            CultureInfo.InvariantCulture,
            IdentityMessageCatalog.Resolve(IdentityMessageKeys.OtpSmsBody, language), "482913", 10, act);

        text.Should().Contain("482913").And.Contain("10").And.Contain(act);

        if (language is "en" or "fr")
        {
            text.Should().MatchRegex("^[" + string.Concat(Cheap.Select(one => $"\\u{(int)one:x4}")) + "]{1,160}$");
        }
        else
        {
            text.Length.Should().BeLessThanOrEqualTo(2 * 67);
        }
    }

    [Theory]
    [InlineData(IdentityMessageKeys.OtpSmsBody)]
    [InlineData(IdentityMessageKeys.OtpEmailBody)]
    public void No_two_codes_read_the_same(string body)
    {
        foreach (var language in IdentityMessageCatalog.SupportedLanguages)
        {
            IdentityMessageCatalog.Resolve(body, language).Should().Contain("{2}", $"{language} has to say what it is for");
            Enum.GetValues<OtpPurpose>()
                .Select(purpose => IdentityMessageCatalog.Resolve(IdentityMessageKeys.OtpActFor(purpose), language))
                .Should().OnlyHaveUniqueItems();
        }
    }

    [Fact]
    public void Everything_that_needs_a_code_has_one_of_its_own() =>
        StepUpScopes.All.Select(StepUpPurposes.For).Should().HaveCount(2).And.OnlyHaveUniqueItems();

    [Theory]
    [InlineData("step_up")]
    [InlineData("withdrawal")]
    [InlineData("payoutdestination")]
    public void A_code_about_money_is_not_sent_again_by_number(string purpose) =>
        IdentityValueParser.TryParseOtpPurpose(purpose, out _).Should().BeFalse("whoever wants one signs in and asks");

    [Fact]
    public void Messages_resolve_in_the_requested_language()
    {
        IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "fr")
            .Should().Be("Un numéro de téléphone est requis.");
    }

    [Fact]
    public void A_regional_tag_falls_back_to_its_base_language()
    {
        IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "pt-BR")
            .Should().Be(IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "pt"));
    }

    [Fact]
    public void An_unsupported_language_falls_back_to_english()
    {
        IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "sw")
            .Should().Be(IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "en"));
    }

    [Fact]
    public void A_null_language_falls_back_to_english()
    {
        IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, null)
            .Should().Be(IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "en"));
    }

    [Fact]
    public void An_unknown_key_returns_itself_so_the_gap_is_visible()
    {
        IdentityMessageCatalog.Resolve("identity.validation.does.not.exist", "en")
            .Should().Be("identity.validation.does.not.exist");
    }

    [Fact]
    public void Language_matching_is_case_insensitive()
    {
        IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "FR")
            .Should().Be(IdentityMessageCatalog.Resolve(IdentityMessageKeys.PhoneRequired, "fr"));
    }
}
