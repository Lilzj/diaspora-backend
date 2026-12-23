using Diaspora.Application.Identity.Legal;
using Diaspora.Domain.Identity.Agreements;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Legal;

/// <summary>
/// Which version of a text applies, and which member still has to be asked about it (owner's decision 8,
/// 23 Dec 2026). The rules here are the platform's; the texts are made up.
/// </summary>
public sealed class LegalTextsTests
{
    private static readonly UserId Member = UserId.New();

    /// <summary>Noon, 15 March 2027.</summary>
    private readonly FakeClock _clock = new(new DateTimeOffset(2027, 3, 15, 12, 0, 0, TimeSpan.Zero));

    // ── Which version applies ───────────────────────────────────────────────────────────────

    [Fact]
    public void The_newest_version_applies_and_the_terms_come_first()
    {
        var texts = Texts(Privacy("2027-01-01"), Terms("2027-02-01"), Terms("2027-03-01"), Terms("2027-01-01"));

        Named(texts.Current()).Should().Equal("terms 2027-03-01", "privacy 2027-01-01");
    }

    [Fact]
    public void A_version_applies_from_its_day_and_not_before()
    {
        var texts = Texts(Terms("2027-01-01"), Terms("2027-03-16"));

        Named(texts.Current()).Should().Equal("terms 2027-01-01");
        texts.Find("terms", "2027-03-16").Should().NotBeNull("it can be read before it applies");

        _clock.Set(new DateTimeOffset(2027, 3, 16, 0, 0, 0, TimeSpan.Zero));

        Named(texts.Current()).Should().Equal("terms 2027-03-16");
    }

    [Fact]
    public void A_draft_never_takes_the_place_of_an_approved_text()
    {
        Named(Texts(Terms("2027-01-01"), Terms("2027-03-01", draft: true)).Current())
            .Should().Equal("terms 2027-01-01");
    }

    [Fact]
    public void While_there_are_only_drafts_the_newest_is_shown()
    {
        Named(Texts(Terms("2027-01-01", draft: true), Terms("2027-02-01", draft: true)).Current())
            .Should().Equal("terms 2027-02-01");
    }

    [Theory]
    [InlineData("terms", "2027-01-01", true)]
    [InlineData("terms", "2027-02-01", true)]
    [InlineData("terms", "2027-01-02", false)]
    [InlineData("privacy", "2027-01-01", false)]
    [InlineData("TERMS", "2027-01-01", false)]
    [InlineData("", "", false)]
    public void A_version_is_found_by_its_own_name_whether_or_not_it_still_applies(
        string document, string version, bool found)
    {
        (Texts(Terms("2027-01-01"), Terms("2027-02-01")).Find(document, version) is not null).Should().Be(found);
    }

    // ── Who still has to be asked ───────────────────────────────────────────────────────────

    [Fact]
    public void A_draft_asks_nobody()
    {
        Texts(Terms("2027-01-01", draft: true), Privacy("2027-01-01", draft: true)).WaitingFor([]).Should().BeEmpty();
    }

    [Fact]
    public void A_member_from_before_is_asked_about_both_texts()
    {
        Named(Texts(Privacy("2027-01-01"), Terms("2027-01-01")).WaitingFor([]))
            .Should().Equal("terms 2027-01-01", "privacy 2027-01-01");
    }

    [Fact]
    public void A_member_who_agreed_to_the_version_that_applies_is_not_asked()
    {
        var texts = Texts(Terms("2027-01-01"), Privacy("2027-01-01"));

        Named(texts.WaitingFor([Agreed("terms", "2027-01-01")]))
            .Should().Equal(["privacy 2027-01-01"], "one text says nothing about the other");
        texts.WaitingFor([Agreed("terms", "2027-01-01"), Agreed("privacy", "2027-01-01")]).Should().BeEmpty();
    }

    [Fact]
    public void A_new_version_that_everybody_has_to_accept_asks_again()
    {
        Named(Texts(Terms("2027-01-01"), Terms("2027-03-01")).WaitingFor([Agreed("terms", "2027-01-01")]))
            .Should().Equal("terms 2027-03-01");
    }

    [Fact]
    public void A_corrected_spelling_asks_nobody_who_agreed_to_what_it_corrects()
    {
        Texts(Terms("2027-01-01"), Terms("2027-03-01", asks: false)).WaitingFor([Agreed("terms", "2027-01-01")])
            .Should().BeEmpty();
    }

    /// <summary>
    /// The correction does not ask anybody, and the text it corrects did. Somebody who had not answered yet when
    /// the correction came is still asked, and shown the words that apply.
    /// </summary>
    [Fact]
    public void A_corrected_spelling_does_not_end_the_question_for_somebody_who_has_not_answered()
    {
        Named(Texts(Terms("2027-01-01"), Terms("2027-03-01", asks: false)).WaitingFor([]))
            .Should().Equal("terms 2027-03-01");
    }

    [Fact]
    public void Somebody_who_agreed_to_a_corrected_version_has_agreed_to_what_it_corrects()
    {
        Texts(Terms("2027-01-01"), Terms("2027-02-01", asks: false), Terms("2027-03-01", asks: false))
            .WaitingFor([Agreed("terms", "2027-02-01")])
            .Should().BeEmpty();
    }

    [Fact]
    public void A_text_that_nobody_has_to_accept_asks_nobody()
    {
        Texts(Terms("2027-01-01", asks: false)).WaitingFor([]).Should().BeEmpty();
    }

    [Fact]
    public void A_version_that_does_not_apply_yet_asks_nobody()
    {
        Texts(Terms("2027-01-01"), Terms("2027-03-16")).WaitingFor([Agreed("terms", "2027-01-01")])
            .Should().BeEmpty();
    }

    /// <summary>Agreeing to a draft is on record, and is not agreeing to the text that was approved later.</summary>
    [Theory]
    [InlineData("2027-01-01")]
    [InlineData("2027-02-01")]
    public void Somebody_who_agreed_to_a_draft_is_asked_about_the_approved_text(string draft)
    {
        Named(Texts(Terms(draft, draft: true), Terms("2027-01-15")).WaitingFor([Agreed("terms", draft)]))
            .Should().Equal("terms 2027-01-15");
    }

    // ── The record itself ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("cookies", "2027-01-01", "sign-up")]
    [InlineData("terms", "2027-01-01", "the kitchen")]
    [InlineData("terms", " ", "sign-up")]
    [InlineData("terms", "a version longer than any version is", "sign-up")]
    public void A_record_that_could_not_be_read_later_is_not_made(string document, string version, string place)
    {
        var record = () => MemberAgreement.Record(Member, document, version, place, _clock.UtcNow);

        record.Should().Throw<ArgumentException>();
    }

    private LegalTexts Texts(params LegalText[] texts) => new(texts, _clock);

    private static LegalText Terms(string version, bool draft = false, bool asks = true) =>
        Text(MemberAgreement.Documents.Terms, version, draft, asks);

    private static LegalText Privacy(string version, bool draft = false, bool asks = true) =>
        Text(MemberAgreement.Documents.Privacy, version, draft, asks);

    private static LegalText Text(string document, string version, bool draft, bool asks) => new()
    {
        Document = document,
        Title = document,
        Version = version,
        IsDraft = draft,
        MustBeAccepted = asks,
        Introduction = $"The {document} of {version}.",
        Sections = [new LegalTextSection { Heading = "A heading", Paragraphs = ["A paragraph."] }]
    };

    private MemberAgreement Agreed(string document, string version) =>
        MemberAgreement.Record(Member, document, version, MemberAgreement.Places.SignUp, _clock.UtcNow);

    private static IEnumerable<string> Named(IEnumerable<LegalText> texts) =>
        texts.Select(text => $"{text.Document} {text.Version}");
}
