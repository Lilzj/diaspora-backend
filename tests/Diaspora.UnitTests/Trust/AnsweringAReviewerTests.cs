using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Domain.Events;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// A reviewer who cannot decide asks the person for more, and the person sends it — 23 Dec 2026. What the check does
/// with it; the integration suite of the same name follows the form that brings it.
/// </summary>
public sealed class AnsweringAReviewerTests
{
    private const string FirstWords = "I moved for work.";
    private const string Words = "There is nothing on the back of the card.";

    private static readonly DateTimeOffset Sent = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Asked = Sent.AddDays(1);
    private static readonly DateTimeOffset Answered = Sent.AddDays(5);
    private static readonly TimeSpan Sla = TimeSpan.FromHours(48);

    private static readonly UserId Reviewer = UserId.New();

    [Fact]
    public void An_answer_goes_to_whoever_is_free_with_the_whole_time_again()
    {
        var check = Waiting();
        check.ClearDomainEvents();

        check.Answer(Words, Answered, Sla);

        check.Status.Should().Be(VerificationStatus.Pending);
        check.AssignedReviewerId.Should().BeNull();
        check.AssignedAt.Should().BeNull();
        check.ReviewDueAt.Should().Be(Answered + Sla);
        check.SubmittedAt.Should().Be(Sent);
        check.AnsweredAt.Should().Be(Answered);
        check.RejectionReason.Should().BeNull("nothing is asked of the person any more");
        check.RejectionDetails.Should().BeNull();

        var submitted = check.DomainEvents.OfType<VerificationSubmittedDomainEvent>().Should().ContainSingle().Subject;
        submitted.IsAnswer.Should().BeTrue("the account moved when the check was sent");
        submitted.At.Should().Be(Answered);
    }

    [Fact]
    public void The_history_holds_the_question_and_the_answer()
    {
        var check = Waiting();
        check.AnsweredAt.Should().BeNull();

        check.Answer(Words, Answered);

        check.Reviews.Select(step => (step.ToStatus, step.Notes, step.IsAnswer)).Should().Equal(
            (VerificationStatus.NeedMoreInfo, "Please send the back of the card.", false),
            (VerificationStatus.Pending, Words, true));
        check.SupportingNotes.Should().Be(FirstWords, "that is what they wrote when they asked");
    }

    [Fact]
    public void A_first_form_is_not_an_answer()
    {
        var check = Check();

        check.DomainEvents.OfType<VerificationSubmittedDomainEvent>().Single().IsAnswer.Should().BeFalse();
        check.AnsweredAt.Should().BeNull();
    }

    [Theory]
    [InlineData(VerificationStatus.Pending)]
    [InlineData(VerificationStatus.UnderReview)]
    [InlineData(VerificationStatus.Rejected)]
    public void Nobody_answers_what_was_not_asked(VerificationStatus status)
    {
        var check = Check();

        if (status == VerificationStatus.UnderReview)
        {
            check.Assign(Reviewer, Asked);
        }
        else if (status == VerificationStatus.Rejected)
        {
            check.Reject(Reviewer, "Compliance", VerificationRejectionReason.INVALID_DOCUMENT, "Unreadable.", Asked);
        }

        var answer = () => check.Answer(Words, Answered);

        answer.Should().Throw<DomainException>();
        check.Status.Should().Be(status);
    }

    /// <summary>A file that nothing on the check names would outlive the account it came from.</summary>
    [Fact]
    public void A_selfie_that_is_replaced_stays_with_the_evidence()
    {
        var check = Waiting();
        check.WithSelfie("selfie-1");
        check.Documents.Should().ContainSingle("it is the one that is there already");

        check.WithSelfie("selfie-2");
        check.Answer(null, Answered);
        check.Approve(Reviewer, "Compliance", null, Answered.AddHours(1));

        check.SelfieStorageKey.Should().Be("selfie-2");
        check.Documents.Select(document => (document.StorageKey, document.Status)).Should().BeEquivalentTo(new[]
        {
            ("passport-1", VerificationDocumentStatus.Accepted),
            ("selfie-1", VerificationDocumentStatus.Superseded)
        });
    }

    /// <summary>This is what tells an answer from a form that arrives twice.</summary>
    [Fact]
    public void A_check_knows_what_it_has_been_sent()
    {
        var check = Waiting();
        check.WithSelfie("selfie-2");
        check.AttachDocument(VerificationDocumentType.Passport, "passport-2", Answered);
        check.Answer(Words, Answered);

        foreach (var file in new[] { "passport-1", "passport-2", "selfie-1", "selfie-2", " passport-1 ", " ", null })
        {
            check.HasFile(file).Should().BeTrue();
        }

        foreach (var words in new[] { FirstWords, Words, $" {Words} ", " ", null })
        {
            check.HasWords(words).Should().BeTrue();
        }

        check.HasFile("passport-3").Should().BeFalse();
        check.HasWords("Please send the back of the card.").Should().BeFalse("the reviewer wrote that");
    }

    /// <summary>An identity check as it is sent, with something written beside it.</summary>
    private static VerificationRequest Check()
    {
        var check = VerificationRequest.Open(UserId.New(), VerificationType.Identity, Sent)
            .WithNotes(FirstWords)
            .WithSelfie("selfie-1");
        check.AttachDocument(VerificationDocumentType.Passport, "passport-1", Sent);
        check.Queue(Sent, Sla);

        return check;
    }

    /// <summary>One that a reviewer has taken, and cannot decide.</summary>
    private static VerificationRequest Waiting()
    {
        var check = Check();
        check.Assign(Reviewer, Asked);
        check.RequestMoreInformation(Reviewer, "Compliance", "Please send the back of the card.", Asked);

        return check;
    }
}
