using Diaspora.Modules.Trust.Application.Verifications;
using Diaspora.Modules.Trust.Domain;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// What the person is told and the reviewer's note for the team, in the one entry of the history that keeps both —
/// 24 Dec 2026. The integration suite of the same name follows them to whoever reads them.
/// </summary>
public sealed class DecisionNotesTests
{
    private const string Told = "The photo is too dark to read.";
    private const string Note = "The same photo came with another check last week.";

    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly UserId Reviewer = UserId.New();

    [Theory]
    [InlineData(ReviewDecision.PartiallyApprove)]
    [InlineData(ReviewDecision.Reject)]
    [InlineData(ReviewDecision.NeedMoreInfo)]
    [InlineData(ReviewDecision.Revoke)]
    public void The_entry_says_which_of_the_two_was_for_the_team(ReviewDecision decision)
    {
        var check = Decided(decision, Told, Note);

        check.Reviews[^1].Notes.Should().Be($"{Told}\n\nNote for the team: {Note}");
        check.RejectionDetails.Should().Be(Told, "the person reads this");
        check.DomainEvents.Select(raised => raised.ToString()).Should()
            .Contain(raised => raised!.Contains(Told)).And
            .NotContain(raised => raised!.Contains(Note), "what is announced is for the person");
    }

    [Theory]
    [InlineData(ReviewDecision.PartiallyApprove, null)]
    [InlineData(ReviewDecision.Reject, "")]
    [InlineData(ReviewDecision.NeedMoreInfo, "  ")]
    [InlineData(ReviewDecision.Revoke, null)]
    public void Without_a_note_the_entry_is_what_the_person_was_told(ReviewDecision decision, string? note) =>
        Decided(decision, Told, note).Reviews[^1].Notes.Should().Be(Told);

    [Fact]
    public void A_note_is_kept_when_the_person_was_told_no_more_than_the_reason()
    {
        var check = Decided(ReviewDecision.Reject, told: null, Note);

        check.Reviews[^1].Notes.Should().Be($"Note for the team: {Note}");
        check.RejectionDetails.Should().BeNull();
    }

    /// <summary>An entry has room for 2,000 characters. Whatever went beyond that used to be cut off without a word.</summary>
    [Theory]
    [InlineData(ReviewDecision.PartiallyApprove)]
    [InlineData(ReviewDecision.Reject)]
    [InlineData(ReviewDecision.NeedMoreInfo)]
    [InlineData(ReviewDecision.Revoke)]
    public void What_does_not_fit_into_the_entry_is_refused(ReviewDecision decision)
    {
        var told = new string('t', VerificationRequest.MaxRejectionDetailsLength);
        var note = new string('n', VerificationReview.MaxNotesLength - $"{told}\n\nNote for the team: ".Length);

        Complaints(decision, told, note).Should().BeEmpty();
        Decided(decision, told, note).Reviews[^1].Notes.Should().EndWith($": {note}");

        Complaints(decision, told, $"{note}n").Should().Equal(
            "What the member is told and the note for the team are kept together, with room for 2,000 characters. "
            + "Shorten one of them.");
    }

    [Theory]
    [InlineData(ReviewDecision.Approve)]
    [InlineData(ReviewDecision.Escalate)]
    public void Where_the_person_is_told_nothing_the_note_has_the_entry_to_itself(ReviewDecision decision)
    {
        var note = new string('n', VerificationReview.MaxNotesLength);

        Complaints(decision, Told, note).Should().BeEmpty();
        Decided(decision, Told, note).Reviews[^1].Notes.Should().Be(note);
    }

    private static IEnumerable<string> Complaints(ReviewDecision decision, string told, string note) =>
        new ReviewVerificationCommandValidator()
            .Validate(new ReviewVerificationCommand
            {
                VerificationId = Guid.NewGuid(),
                Decision = decision,
                RejectionReason = VerificationRejectionReason.ILLEGIBLE_DOCUMENT,
                Details = told,
                Notes = note
            })
            .Errors.Select(error => error.ErrorMessage);

    private static VerificationRequest Decided(ReviewDecision decision, string? told, string? note)
    {
        var check = VerificationRequest.Open(UserId.New(), VerificationType.Identity, Now);
        check.Queue(Now);

        switch (decision)
        {
            case ReviewDecision.Approve:
                check.Approve(Reviewer, "Compliance", note, Now);
                break;
            case ReviewDecision.PartiallyApprove:
                check.PartiallyApprove(Reviewer, "Compliance", told!, note, Now);
                break;
            case ReviewDecision.Reject:
                check.Reject(
                    Reviewer, "Compliance", VerificationRejectionReason.ILLEGIBLE_DOCUMENT, told, Now, note);
                break;
            case ReviewDecision.NeedMoreInfo:
                check.RequestMoreInformation(Reviewer, "Compliance", told!, Now, note);
                break;
            case ReviewDecision.Escalate:
                check.Escalate(Reviewer, "Compliance", note, Now);
                break;
            case ReviewDecision.Revoke:
                check.Approve(Reviewer, "Compliance", null, Now);
                check.Revoke(Reviewer, "Compliance", told!, Now, note);
                break;
        }

        return check;
    }
}
