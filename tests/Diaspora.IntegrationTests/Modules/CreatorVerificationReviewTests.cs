using System.Net;
using System.Net.Http.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Verification;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The list a reviewer works from, and deciding what is on it, over HTTP as the people concerned.
/// <para>
/// The applications are put in place through the aggregate, because what is being tested turns on
/// dates that no request can choose. They are dated years ago, so they come before anything else the
/// shared database holds, and every test looks only at its own.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class CreatorVerificationReviewTests : TrustOutcomeTestBase
{
    private const string Creators = "/api/v1/creators";
    private const string Queue = $"{Creators}/verification/review";
    private const string Mine = $"{Creators}/me/verification";

    /// <summary>Whoever on the staff did the earlier steps of a story. Never anybody who signs in.</summary>
    private static readonly Guid Somebody = Guid.NewGuid();

    public CreatorVerificationReviewTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Who may read it ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Only_a_reviewer_reads_the_list()
    {
        await ApplicationAsync(application => Submit(application, Day(1)));

        (await SignedOut().Client.GetAsync(Queue)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await (await MemberAsync()).Client.GetAsync(Queue)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await QueueAsync(await StaffAsync("Moderator"))).Should().NotBeEmpty();
        (await QueueAsync(await StaffAsync("Admin"))).Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_member_sees_their_own_application_and_no_other()
    {
        var first = await MemberAsync();
        var second = await MemberAsync();
        var theFirsts = await ApplicationAsync(application => Submit(application, Day(1)), first);
        var theSeconds = await ApplicationAsync(application => Submit(application, Day(1)), second);

        (await MineAsync(first)).ApplicationId.Should().Be(theFirsts);
        (await MineAsync(second)).ApplicationId.Should().Be(theSeconds);
    }

    /// <summary>
    /// The hardest reader to keep it from: staff who applied themselves, so they can open both pages.
    /// </summary>
    [Fact]
    public async Task Nobody_is_told_who_handled_an_application()
    {
        var applicant = await StaffAsync();

        await ApplicationAsync(application =>
        {
            Submit(application, Day(1));
            Done(application.BeginReview(Somebody, Day(2)));
            Done(application.RequestInformation(Somebody, ["A link to your column"], Day(16), Day(3)));
            Submit(application, Day(5));
            Done(application.BeginReview(Somebody, Day(6)));
            Done(application.Reject(Somebody, "The link does not open.", Day(7)));
            Done(application.Appeal("It opens now.", Day(8)));
        }, applicant);

        (await applicant.Client.GetStringAsync(Mine)).Should().NotContain(Somebody.ToString());
        (await applicant.Client.GetStringAsync($"{Queue}?take=100")).Should().NotContain(Somebody.ToString());
    }

    // ── What is on it, and in which order ────────────────────────────────────────────────────

    /// <summary>
    /// By the date they were handed in, the appeal would come first. It has waited the shortest: until
    /// the member appealed there was nothing for a reviewer to do.
    /// </summary>
    [Fact]
    public async Task Whoever_has_waited_longest_comes_first()
    {
        var appealed = await ApplicationAsync(application =>
        {
            Submit(application, Day(1));
            Done(application.BeginReview(Somebody, Day(2)));
            Done(application.Reject(Somebody, "Too little to go on.", Day(3)));
            Done(application.Appeal("There is more now.", Day(20)));
        });

        var answered = await ApplicationAsync(application =>
        {
            Submit(application, Day(4));
            Done(application.RequestInformation(Somebody, ["A link to your column"], null, Day(8)));
            Submit(application, Day(12));
        });

        var untouched = await ApplicationAsync(application => Submit(application, Day(10)));

        var pickedUp = await ApplicationAsync(application =>
        {
            Submit(application, Day(5));
            Done(application.BeginReview(Somebody, Day(15)));
        });

        var listed = Among(await QueueAsync(await StaffAsync()), appealed, answered, untouched, pickedUp);

        listed.Select(item => item.ApplicationId).Should().Equal(pickedUp, untouched, answered, appealed);
        listed.Select(item => item.WaitingSince).Should().Equal(Day(5), Day(10), Day(12), Day(20));
        listed.Select(item => item.State).Should().Equal("UnderReview", "Submitted", "Submitted", "AppealPending");
    }

    [Fact]
    public async Task Nothing_is_listed_that_does_not_need_a_reviewer()
    {
        var draft = await ApplicationAsync(_ => { });

        var backWithTheCreator = await ApplicationAsync(application =>
        {
            Submit(application, Day(1));
            Done(application.RequestInformation(Somebody, ["A link to your column"], null, Day(2)));
        });

        var approved = await ApplicationAsync(application =>
        {
            Submit(application, Day(1));
            Done(application.BeginReview(Somebody, Day(2)));
            Done(application.Approve(Somebody, null, Day(3)));
        });

        var refused = await ApplicationAsync(application =>
        {
            Submit(application, Day(1));
            Done(application.BeginReview(Somebody, Day(2)));
            Done(application.Reject(Somebody, "Too little to go on.", Day(3)));
        });

        var suspended = await ApplicationAsync(application =>
        {
            Submit(application, Day(1));
            Done(application.Suspend(Somebody, "The work is somebody else's.", Day(2)));
        });

        var waiting = await ApplicationAsync(application => Submit(application, Day(1)));

        Among(await QueueAsync(await StaffAsync()), draft, backWithTheCreator, approved, refused, suspended, waiting)
            .Should().ContainSingle().Which.ApplicationId.Should().Be(waiting);
    }

    /// <summary>
    /// A lone reviewer cannot decide the appeals against their own refusals. Asking for one state is how
    /// they keep those from filling the page.
    /// </summary>
    [Fact]
    public async Task The_list_can_be_narrowed_to_one_state()
    {
        var submitted = await ApplicationAsync(application => Submit(application, Day(1)));

        var appealed = await ApplicationAsync(application =>
        {
            Submit(application, Day(1));
            Done(application.BeginReview(Somebody, Day(2)));
            Done(application.Reject(Somebody, "Too little to go on.", Day(3)));
            Done(application.Appeal("There is more now.", Day(4)));
        });

        var reviewer = await StaffAsync();

        Among(await QueueAsync(reviewer, "?state=Submitted&take=100"), submitted, appealed)
            .Should().ContainSingle().Which.ApplicationId.Should().Be(submitted);
        Among(await QueueAsync(reviewer, "?state=AppealPending&take=100"), submitted, appealed)
            .Should().ContainSingle().Which.ApplicationId.Should().Be(appealed);

        (await QueueAsync(reviewer, "?take=1")).Should().ContainSingle();
        (await reviewer.Client.GetAsync($"{Queue}?state=Approved"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "ignoring it would answer another question");
    }

    // ── What a decision is made on ───────────────────────────────────────────────────────────

    [Fact]
    public async Task A_reviewer_reads_who_is_asking_what_they_meet_and_what_was_said()
    {
        // Trust has checked this one's identity, and they have published nothing.
        var creator = await MemberAsync();
        await DecideAsync(await AskAboutThemselvesAsync(creator), Approve);

        var id = await ApplicationAsync(application =>
        {
            application.AttachEvidence(Guid.NewGuid(), "portfolio", "Portfolio 1", Day(1))
                .IsSuccess.Should().BeTrue();
            Done(application.Submit([], [], "I write about moving to Leeds.", null, Day(1)));
            Done(application.BeginReview(Somebody, Day(2)));
            Done(application.RequestInformation(Somebody, ["A link to your column"], Day(16), Day(3)));
            Submit(application, Day(6));
        }, creator);

        var item = Among(await QueueAsync(await StaffAsync()), id).Should().ContainSingle().Subject;

        item.Creator.UserId.Should().Be(creator.Id);
        item.Creator.DisplayName.Should().Be((await ProfileAsync(creator.Id)).DisplayName);
        item.SubmittedAt.Should().Be(Day(6));

        var requirements = item.Requirements.ToDictionary(requirement => requirement.Key);
        requirements["identity-verified"].IsMet.Should().BeTrue("Trust has checked who they are");
        requirements["good-standing"].IsMet.Should().BeTrue();
        requirements["publications"].Should().Match<Requirement>(
            requirement => !requirement.IsMet && requirement.Current == 0 && requirement.Target == 3);
        requirements["followers"].Should().Match<Requirement>(
            requirement => !requirement.IsMet && requirement.Current == 0 && requirement.Target == 10);

        item.Evidence.Should().ContainSingle().Which.Label.Should().Be("Portfolio 1");

        item.InformationRequests.Should().Equal(new InformationRequested("A link to your column", Day(3)));
        item.RespondByAt.Should().Be(Day(16));
        item.Note.Should().Be("I write about moving to Leeds.");
        item.AppealReason.Should().BeNull();
        item.RefusalReason.Should().BeNull();
        item.CanDecide.Should().BeTrue();
        item.CannotDecideReason.Should().BeNull();

        (await MineAsync(creator)).RespondByAt.Should().BeNull("the creator has answered");
    }

    /// <summary>Somebody Trust has not checked, beside somebody it has, in one answer.</summary>
    [Fact]
    public async Task Each_creators_identity_is_their_own_in_a_list_of_several()
    {
        var checkedByTrust = await MemberAsync();
        await DecideAsync(await AskAboutThemselvesAsync(checkedByTrust), Approve);

        var known = await ApplicationAsync(application => Submit(application, Day(1)), checkedByTrust);
        var unknown = await ApplicationAsync(application => Submit(application, Day(2)));

        Among(await QueueAsync(await StaffAsync()), known, unknown)
            .Select(item => item.Requirements.Single(requirement => requirement.Key == "identity-verified").IsMet)
            .Should().Equal(true, false);
    }

    [Fact]
    public async Task An_appeal_is_read_beside_the_refusal_and_what_was_said_at_first()
    {
        var id = await ApplicationAsync(application =>
        {
            Done(application.Submit([], [], "I write about moving to Leeds.", null, Day(1)));
            Done(application.BeginReview(Somebody, Day(2)));
            Done(application.Reject(Somebody, "Too few pieces so far.", Day(3)));
            Done(application.Appeal("I have published three more.", Day(4)));
        });

        var item = Among(await QueueAsync(await StaffAsync()), id).Should().ContainSingle().Subject;

        item.Note.Should().Be("I write about moving to Leeds.");
        item.RefusalReason.Should().Be("Too few pieces so far.");
        item.AppealReason.Should().Be("I have published three more.");
    }

    // ── Who may decide ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_reviewers_own_application_says_that_it_is_not_theirs_to_decide()
    {
        var applicant = await StaffAsync();
        var colleague = await StaffAsync();
        var id = await ApplicationAsync(application => Submit(application, Day(1)), applicant);

        var asTheApplicant = Among(await QueueAsync(applicant), id).Should().ContainSingle().Subject;
        asTheApplicant.CanDecide.Should().BeFalse();
        asTheApplicant.CannotDecideReason.Should().Be("You cannot decide an application you made.");

        Among(await QueueAsync(colleague), id).Should().ContainSingle().Which.CanDecide.Should().BeTrue();

        await RefusedAsync(applicant, id, new { action = "review" },
            HttpStatusCode.Forbidden, "creator.review.self");
    }

    /// <summary>The app tells the creator: "A different reviewer will look at it."</summary>
    [Fact]
    public async Task An_appeal_is_decided_by_a_different_reviewer()
    {
        var creator = await MemberAsync();
        var refuser = await StaffAsync();
        var colleague = await StaffAsync();
        var id = await ApplicationAsync(application => Submit(application, Day(1)), creator);

        await DecidedAsync(refuser, id, new { action = "review" });
        await DecidedAsync(refuser, id, new { action = "reject", reason = "Too few pieces so far." });
        await SucceededAsync(await creator.Client.PostAsJsonAsync(
            $"{Mine}/appeal", new { reason = "I have published three more." }, JsonOptions));

        var asTheRefuser = Among(await QueueAsync(refuser), id).Should().ContainSingle().Subject;
        asTheRefuser.CanDecide.Should().BeFalse();
        asTheRefuser.CannotDecideReason.Should().Be(
            "You refused this application, so somebody else has to decide the appeal.");

        foreach (var decision in new object[]
                 {
                     new { action = "approve" },
                     new { action = "reject", reason = "Still too few." },
                     new { action = "suspend", reason = "Still too few." }
                 })
        {
            await RefusedAsync(refuser, id, decision,
                HttpStatusCode.Forbidden, "creator.review.same-reviewer");
        }

        Among(await QueueAsync(colleague), id).Should().ContainSingle().Which.CanDecide.Should().BeTrue();
        await DecidedAsync(colleague, id, new { action = "approve" });

        (await MineAsync(creator)).State.Should().Be("Approved");
        Among(await QueueAsync(colleague), id).Should().BeEmpty("nobody is waiting any more");
    }

    // ── What a decision has to say ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("reject", "Rejected")]
    [InlineData("suspend", "Suspended")]
    public async Task A_refusal_and_a_suspension_say_why(string action, string state)
    {
        var creator = await MemberAsync();
        var reviewer = await StaffAsync();
        var id = await ApplicationAsync(application => Submit(application, Day(1)), creator);
        await DecidedAsync(reviewer, id, new { action = "review" });

        await RefusedAsync(reviewer, id, new { action },
            HttpStatusCode.BadRequest, "creator.verification.reason-required");
        await RefusedAsync(reviewer, id, new { action, reason = "   " },
            HttpStatusCode.BadRequest, "creator.verification.reason-required");

        (await MineAsync(creator)).State.Should().Be("UnderReview", "nothing was decided");

        await DecidedAsync(reviewer, id, new { action, reason = "The work is somebody else's." });

        var mine = await MineAsync(creator);
        mine.State.Should().Be(state);
        mine.DecisionReason.Should().Be("The work is somebody else's.");
    }

    [Fact]
    public async Task Sending_it_back_says_what_is_missing()
    {
        var creator = await MemberAsync();
        var reviewer = await StaffAsync();
        var id = await ApplicationAsync(application => Submit(application, Day(1)), creator);

        await RefusedAsync(reviewer, id, new { action = "more-information" },
            HttpStatusCode.BadRequest, "creator.verification.request-empty");

        await DecidedAsync(reviewer, id, new
        {
            action = "more-information",
            informationRequested = new[] { "A link to your column" }
        });

        var mine = await MineAsync(creator);
        mine.State.Should().Be("MoreInformationRequired");
        mine.InformationRequested.Should().Equal("A link to your column");
    }

    // ── The story so far ─────────────────────────────────────────────────────────────────────

    private static DateTimeOffset Day(int day) => new(2020, 1, day, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// An application taken as far as <paramref name="story"/> takes it. For a creator nobody has to sign
    /// in as, unless one is given.
    /// </summary>
    private async Task<Guid> ApplicationAsync(Action<CreatorVerificationApplication> story, Person? creator = null)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        CreatorProfile profile;

        if (creator is null)
        {
            profile = CreatorProfile.Open(
                CreatorId.From(Guid.NewGuid()), Guid.NewGuid(), "Ama Mensah", "GB", Day(1));
            db.Add(profile);
        }
        else
        {
            // Registering opened it, once the news of it arrives.
            await Factory.DrainOutboxAsync();
            profile = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == creator.Id);
        }

        var application = CreatorVerificationApplication.Start(
            CreatorVerificationApplicationId.From(Guid.NewGuid()), profile.Id, profile.UserId, Day(1));
        story(application);
        db.Add(application);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return application.Id.Value;
    }

    private static void Submit(CreatorVerificationApplication application, DateTimeOffset at) =>
        Done(application.Submit([], [], null, null, at));

    private static void Done(Result step) => step.IsSuccess.Should().BeTrue(step.Error.Code);

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    private static async Task<List<Waiting>> QueueAsync(Person reader, string query = "?take=100")
    {
        var response = await reader.Client.GetAsync($"{Queue}{query}");
        await SucceededAsync(response);

        return await IdentityApiClient.ReadDataAsync<List<Waiting>>(response);
    }

    /// <summary>What the list says about these applications, in the order it says it.</summary>
    private static List<Waiting> Among(IEnumerable<Waiting> listed, params Guid[] applications) =>
        listed.Where(item => applications.Contains(item.ApplicationId)).ToList();

    private static async Task<Application> MineAsync(Person creator) =>
        await IdentityApiClient.ReadDataAsync<Application>(await creator.Client.GetAsync(Mine));

    private static Task<HttpResponseMessage> SendAsync(Person reviewer, Guid application, object decision) =>
        reviewer.Client.PostAsJsonAsync($"{Creators}/verification/{application}/decide", decision, JsonOptions);

    private static async Task DecidedAsync(Person reviewer, Guid application, object decision) =>
        await SucceededAsync(await SendAsync(reviewer, application, decision));

    private static async Task RefusedAsync(
        Person reviewer, Guid application, object decision, HttpStatusCode status, string code)
    {
        var response = await SendAsync(reviewer, application, decision);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);
        body.Should().Contain(code);
    }

    private Task<CreatorProfile> ProfileAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<CreatorProfile>().AsNoTracking().SingleAsync(row => row.UserId == userId));

    // ── Wire shapes, re-declared by hand ─────────────────────────────────────────────────────

    private sealed record Waiting(
        Guid ApplicationId,
        string State,
        DateTimeOffset? WaitingSince,
        DateTimeOffset? SubmittedAt,
        Applicant Creator,
        List<Requirement> Requirements,
        List<Material> Evidence,
        List<InformationRequested> InformationRequests,
        DateTimeOffset? RespondByAt,
        string? Note,
        string? RefusalReason,
        string? AppealReason,
        bool CanDecide,
        string? CannotDecideReason);

    private sealed record Applicant(Guid CreatorId, Guid UserId, string DisplayName);

    private sealed record Requirement(string Key, string Label, bool IsMet, long? Current, long? Target);

    private sealed record Material(Guid EvidenceId, string Kind, string Label);

    private sealed record InformationRequested(string Text, DateTimeOffset RequestedAt);

    private sealed record Application(
        Guid? ApplicationId,
        string State,
        string? DecisionReason,
        List<string>? InformationRequested,
        DateTimeOffset? RespondByAt);
}
