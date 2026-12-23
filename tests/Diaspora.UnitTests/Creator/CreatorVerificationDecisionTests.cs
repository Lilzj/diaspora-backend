using Diaspora.Modules.Creator.Application.Mapping;
using Diaspora.Modules.Creator.Application.Verification;
using Diaspora.Modules.Creator.Contracts.V1.Requests;
using Diaspora.Modules.Creator.Contracts.V1.Responses;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Events;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Verification;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Creator;

/// <summary>
/// Who may decide a creator's application, what a decision has to say, and what is still there for
/// the next reviewer to read. The route that lists what is waiting is covered over HTTP.
/// </summary>
public sealed class CreatorVerificationDecisionTests
{
    private const string Review = "review";
    private const string MoreInformation = "more-information";
    private const string Approve = "approve";
    private const string Reject = "reject";
    private const string Suspend = "suspend";

    private readonly Guid _member = Guid.NewGuid();
    private readonly Guid _reviewer = Guid.NewGuid();
    private readonly Guid _colleague = Guid.NewGuid();

    // ── Who may decide ──────────────────────────────────────────────────────────────────────

    /// <summary>Whatever permission the applicant holds, and whatever they try to do with it.</summary>
    [Theory]
    [InlineData(Review)]
    [InlineData(MoreInformation)]
    [InlineData(Approve)]
    [InlineData(Reject)]
    [InlineData(Suspend)]
    public void Nobody_decides_an_application_they_made(string action)
    {
        var application = Submitted();

        application.MayBeDecidedBy(_member).Error.Code.Should().Be("creator.review.self");
        Act(action, application, _member).Error.Code.Should().Be("creator.review.self");

        application.State.Should().Be(CreatorVerificationState.Submitted);
    }

    /// <summary>
    /// Suspending counts. It is allowed from every state, so without the rule it would be a way for the
    /// reviewer who refused somebody to end their appeal.
    /// </summary>
    [Theory]
    [InlineData(Approve)]
    [InlineData(Reject)]
    [InlineData(Suspend)]
    public void An_appeal_is_not_decided_by_whoever_refused_the_application(string action)
    {
        var application = Appealed();

        application.MayBeDecidedBy(_reviewer).Error.Code.Should().Be("creator.review.same-reviewer");
        Act(action, application, _reviewer).Error.Code.Should().Be("creator.review.same-reviewer");

        application.State.Should().Be(CreatorVerificationState.AppealPending);

        application.MayBeDecidedBy(_colleague).IsSuccess.Should().BeTrue();
        Act(action, application, _colleague).IsSuccess.Should().BeTrue();
    }

    /// <summary>The reviewer who refused is the one that matters, not everybody who handled it.</summary>
    [Fact]
    public void A_reviewer_who_only_picked_it_up_may_decide_the_appeal()
    {
        var application = Submitted();
        Done(application.BeginReview(_colleague, Day(2)));
        Done(application.Reject(_reviewer, "Too little to go on.", Day(3)));
        Done(application.Appeal("There is more now.", Day(4)));

        application.MayBeDecidedBy(_colleague).IsSuccess.Should().BeTrue();
    }

    // ── What a decision has to say ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Reject, null)]
    [InlineData(Reject, "")]
    [InlineData(Reject, "   ")]
    [InlineData(Suspend, null)]
    [InlineData(Suspend, "")]
    [InlineData(Suspend, "   ")]
    public void A_refusal_and_a_suspension_need_a_reason(string action, string? reason)
    {
        var application = UnderReview();

        var decided = action == Reject
            ? application.Reject(_reviewer, reason, Day(3))
            : application.Suspend(_reviewer, reason, Day(3));

        decided.Error.Code.Should().Be("creator.verification.reason-required");
        application.State.Should().Be(CreatorVerificationState.UnderReview);
        application.DomainEvents.OfType<CreatorVerificationDecidedDomainEvent>()
            .Should().BeEmpty("nothing was decided");
    }

    [Fact]
    public void An_approval_needs_no_reason() =>
        UnderReview().Approve(_reviewer, null, Day(3)).IsSuccess.Should().BeTrue();

    [Fact]
    public void Asking_for_more_says_what_for()
    {
        var application = UnderReview();

        application.RequestInformation(_reviewer, [], Day(20), Day(3))
            .Error.Code.Should().Be("creator.verification.request-empty");
        application.RequestInformation(_reviewer, ["", "  "], Day(20), Day(3))
            .Error.Code.Should().Be("creator.verification.request-empty");

        application.State.Should().Be(CreatorVerificationState.UnderReview);

        Done(application.RequestInformation(
            _reviewer, [" A link to your column ", "", "A link to your column"], Day(20), Day(3)));

        application.InformationRequests.Select(request => request.Text)
            .Should().Equal("A link to your column");
    }

    // ── What the next reviewer can still read ───────────────────────────────────────────────

    [Fact]
    public void What_was_asked_for_and_by_when_outlasts_the_answer()
    {
        var application = UnderReview();
        Done(application.RequestInformation(_reviewer, ["A link to your column"], Day(20), Day(3)));
        Done(application.Submit([], [], "It is in my bio.", null, Day(5)));

        application.RespondByAt.Should().Be(Day(20), "whoever reads the answer has to see what was asked");
        application.InformationRequests.Should().ContainSingle().Which.RequestedAt.Should().Be(Day(3));

        Done(application.BeginReview(_reviewer, Day(6)));
        Done(application.Reject(_reviewer, "The link does not open.", Day(7)));
        Done(application.Appeal("It opens now.", Day(8)));

        application.RespondByAt.Should().Be(Day(20), "so does whoever reads the appeal");

        Done(application.Approve(_colleague, null, Day(9)));

        application.RespondByAt.Should().BeNull("a renewal a year later is not due on an old date");
    }

    /// <summary>The application keeps the date, so the member's page has to know when it is over.</summary>
    [Fact]
    public void The_member_is_shown_the_deadline_only_while_there_is_something_to_answer()
    {
        var application = UnderReview();
        Done(application.RequestInformation(_reviewer, ["A link to your column"], Day(20), Day(3)));

        AsTheMemberSeesIt(application).RespondByAt.Should().Be(Day(20));

        Done(application.Submit([], [], null, null, Day(5)));
        AsTheMemberSeesIt(application).RespondByAt.Should().BeNull("they have answered");

        Done(application.BeginReview(_reviewer, Day(6)));
        Done(application.Reject(_reviewer, "The link does not open.", Day(7)));
        AsTheMemberSeesIt(application).RespondByAt.Should().BeNull("it has been decided");
    }

    [Fact]
    public void An_appeal_does_not_write_over_what_was_said_at_first()
    {
        var application = Submitted("I have written for two years.");
        application.AppealReason.Should().BeNull("nobody has appealed");

        Done(application.BeginReview(_reviewer, Day(2)));
        Done(application.Reject(_reviewer, "Too few pieces so far.", Day(3)));
        Done(application.Appeal(" I have published three more. ", Day(4)));

        application.Note.Should().Be("I have written for two years.");
        application.AppealReason.Should().Be("I have published three more.");
    }

    /// <summary>
    /// The list is sorted by this in the database, where <c>CreatorVerificationReviewTests</c> checks
    /// that it comes to the same thing.
    /// </summary>
    [Fact]
    public void A_creator_has_waited_since_they_last_handed_it_in_or_appealed()
    {
        var application = CreatorVerificationApplication.Start(
            CreatorVerificationApplicationId.New(), CreatorId.New(), _member, Day(1));
        application.WaitingSince.Should().BeNull("a draft is the member's to finish");

        Done(application.Submit([], [], null, null, Day(2)));
        application.WaitingSince.Should().Be(Day(2));

        Done(application.BeginReview(_reviewer, Day(4)));
        application.WaitingSince.Should().Be(Day(2), "picking it up is not deciding it");

        Done(application.RequestInformation(_reviewer, ["A link to your column"], null, Day(5)));
        application.WaitingSince.Should().BeNull("it is the member's turn");

        Done(application.Submit([], [], null, null, Day(7)));
        application.WaitingSince.Should().Be(Day(7));

        Done(application.BeginReview(_reviewer, Day(8)));
        Done(application.Reject(_reviewer, "The link does not open.", Day(9)));
        application.WaitingSince.Should().BeNull("it has been decided");

        Done(application.Appeal("It opens now.", Day(12)));
        application.WaitingSince.Should().Be(Day(12), "the appeal is what is waiting");
    }

    /// <summary>
    /// Once an approval has ended the same application is handed in again, with its past still in it. Last
    /// year's refusal is not an answer to this year's application, and it bars nobody from deciding it.
    /// </summary>
    [Fact]
    public void A_renewal_does_not_read_as_an_appeal()
    {
        var application = Appealed();
        Done(application.Approve(_colleague, "Enough now.", Day(5)));
        Done(application.Expire(Day(5).AddYears(1)));
        Done(application.ReturnToDraft(Day(6).AddYears(1)));
        Done(application.Submit([], [], null, null, Day(7).AddYears(1)));

        var read = application.ToReviewResponse(
            CreatorProfile.Open(application.CreatorId, _member, "Ama Mensah", "GB", Day(1)), [], _reviewer);

        read.CanDecide.Should().BeTrue();
        read.WaitingSince.Should().Be(Day(7).AddYears(1));
        read.RefusalReason.Should().BeNull();
        read.AppealReason.Should().BeNull();
    }

    // ── What the routes accept ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Submitted")]
    [InlineData("underreview")]
    [InlineData(" AppealPending ")]
    public void The_list_takes_the_states_that_need_a_reviewer(string? state) =>
        new ListCreatorVerificationsForReviewQueryValidator()
            .Validate(new ListCreatorVerificationsForReviewQuery { State = state })
            .IsValid.Should().BeTrue();

    [Theory]
    [InlineData("Draft")]
    [InlineData("MoreInformationRequired")]
    [InlineData("Approved")]
    [InlineData("waiting")]
    public void The_list_refuses_any_other_state_instead_of_ignoring_it(string state) =>
        new ListCreatorVerificationsForReviewQueryValidator()
            .Validate(new ListCreatorVerificationsForReviewQuery { State = state })
            .IsValid.Should().BeFalse();

    /// <summary>The column holds a thousand characters, so more has to be refused before it gets there.</summary>
    [Fact]
    public void One_thing_asked_for_has_a_length()
    {
        Asking(new string('a', 1000)).Should().BeTrue();
        Asking(new string('a', 1001)).Should().BeFalse();

        static bool Asking(string request) =>
            new DecideCreatorVerificationCommandValidator().Validate(new DecideCreatorVerificationCommand
            {
                ApplicationId = Guid.NewGuid(),
                Request = new DecideCreatorVerificationRequest
                {
                    Action = MoreInformation,
                    InformationRequested = [request]
                }
            }).IsValid;
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static DateTimeOffset Day(int day) => new(2026, 12, day, 9, 0, 0, TimeSpan.Zero);

    private CreatorVerificationApplication Submitted(string? note = null)
    {
        var application = CreatorVerificationApplication.Start(
            CreatorVerificationApplicationId.New(), CreatorId.New(), _member, Day(1));

        Done(application.Submit([], [], note, null, Day(1)));

        return application;
    }

    private CreatorVerificationApplication UnderReview()
    {
        var application = Submitted();
        Done(application.BeginReview(_reviewer, Day(2)));

        return application;
    }

    /// <summary>Refused by <see cref="_reviewer"/>, and under appeal.</summary>
    private CreatorVerificationApplication Appealed()
    {
        var application = UnderReview();
        Done(application.Reject(_reviewer, "Too little to go on.", Day(3)));
        Done(application.Appeal("There is more now.", Day(4)));

        return application;
    }

    private static Result Act(string action, CreatorVerificationApplication application, Guid reviewer) =>
        action switch
        {
            Review => application.BeginReview(reviewer, Day(10)),
            MoreInformation => application.RequestInformation(
                reviewer, ["A link to your column"], null, Day(10)),
            Approve => application.Approve(reviewer, null, Day(10)),
            Reject => application.Reject(reviewer, "Still too little.", Day(10)),
            Suspend => application.Suspend(reviewer, "The work is somebody else's.", Day(10)),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Not something a reviewer does.")
        };

    private static CreatorVerificationResponse AsTheMemberSeesIt(CreatorVerificationApplication application) =>
        application.ToResponse(application.State, []);

    private static void Done(Result step) => step.IsSuccess.Should().BeTrue(step.Error.Code);
}
