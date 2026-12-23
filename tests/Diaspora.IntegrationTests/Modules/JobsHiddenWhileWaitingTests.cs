using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// An employer who asks for their account to be deleted is told it is hidden straight away. A page only they
/// look after goes with the account thirty days later, and so do its jobs, so nobody finds them from the moment
/// they ask (23 Dec 2026). One that somebody else helps run is theirs to go on with.
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class JobsHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/jobs";

    private static readonly TestStreet Street = new(-4.6223, 55.4572);

    public JobsHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task What_an_employer_put_up_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var employer = await MemberAsync();
        var seeker = await MemberAsync();
        var guest = Factory.CreateClient();

        var inTheCountry = await InCountryAsync(seeker.Client, Country, "jobs");

        var words = Words("nurse");
        var (page, job) = await JobAsync(employer, words, Street);
        await SaveAsync(seeker, job);

        var pageAddress = await SlugAsync(guest, $"{Root}/employers/{page}");
        var jobAddress = await SlugAsync(seeker.Client, $"{Root}/{job}");

        await HiddenWhileWaitingAsync(employer, new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Finds(seeker.Client, $"{Root}/search", new { query = words }, job),
            ["the search for one employer"] = Finds(seeker.Client, $"{Root}/search", new { employerId = page }, job),
            ["the list a link carries"] = Lists(seeker.Client, $"{Root}/?q={words}", job),
            ["the list around a point"] = Lists(seeker.Client, $"{Root}/?{Street.Near}", job),
            ["the number in the country"] = Above(
                inTheCountry, () => InCountryAsync(seeker.Client, Country, "jobs")),
            ["what they saved and closes soon"] = Lists(seeker.Client, $"{Root}/candidate/dashboard", job),
            ["the job"] = Opens(seeker.Client, $"{Root}/{job}"),
            ["the job by its address"] = Opens(seeker.Client, $"{Root}/slug/{jobAddress}"),
            ["the employer"] = Opens(guest, $"{Root}/employers/{page}"),
            ["the employer by their address"] = Opens(guest, $"{Root}/employers/{pageAddress}")
        });
    }

    /// <summary>The erasure leaves it to the other owner, so a job there is still answered by somebody.</summary>
    [Fact]
    public async Task An_employer_that_somebody_else_helps_run_stays_with_its_jobs()
    {
        var owner = await MemberAsync();
        var colleague = await MemberAsync();
        var seeker = await MemberAsync();

        var words = Words("porter");
        var (page, job) = await JobAsync(owner, words, Street);

        await Factory.ReadAsync(async db =>
        {
            var team = await db.Set<EmployerProfile>()
                .Include(employer => employer.Members)
                .SingleAsync(employer => employer.Id == EmployerProfileId.From(page));

            team.AddMember(UserId.From(colleague.Id), EmployerMemberRole.Owner, DateTimeOffset.UtcNow)
                .IsSuccess.Should().BeTrue();

            return await db.SaveChangesAsync();
        });

        await AskToBeDeletedAsync(owner);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Finds(seeker.Client, $"{Root}/search", new { query = words }, job),
            ["the job"] = Opens(seeker.Client, $"{Root}/{job}"),
            ["the employer"] = Opens(seeker.Client, $"{Root}/employers/{page}")
        }, 1)).Should().BeEmpty("somebody is still there to answer");

        await AskToBeDeletedAsync(colleague);

        (await Opens(seeker.Client, $"{Root}/{job}")()).Should().Be(0, "nobody is left but people who are leaving");
    }

    /// <summary>What they applied for is their own record too.</summary>
    [Fact]
    public async Task Somebody_who_applied_still_opens_the_job()
    {
        var employer = await MemberAsync();
        var applicant = await MemberAsync();
        var passing = await MemberAsync();

        var (_, job) = await JobAsync(employer, "Gardener", Street);
        await CandidateAsync(applicant);
        var application = (await PostAsync(applicant, $"{Root}/{job}/apply", new { coverLetter = "I like trees." }))
            .GetProperty("applicationId").GetGuid();

        await AskToBeDeletedAsync(employer);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the job"] = Opens(applicant.Client, $"{Root}/{job}"),
            ["their list of applications"] = Lists(applicant.Client, $"{Root}/applications", application)
        }, 1)).Should().BeEmpty("it is on their own record");

        (await Opens(passing.Client, $"{Root}/{job}")()).Should().Be(0);

        await CandidateAsync(passing);
        (await passing.Client.PostAsJsonAsync($"{Root}/{job}/apply", new { coverLetter = "I like trees too." }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "nobody would answer them");
    }

    [Fact]
    public async Task Staff_still_open_the_job_and_the_employer()
    {
        var employer = await MemberAsync();
        var staff = await StaffAsync();

        var (page, job) = await JobAsync(employer, "Night porter", Street);

        await AskToBeDeletedAsync(employer);

        (await Opens(staff.Client, $"{Root}/{job}")()).Should().Be(1);
        (await Opens(staff.Client, $"{Root}/employers/{page}")()).Should().Be(1);
    }

    /// <summary>A link that says more than "not found" would tell a stranger that somebody is leaving.</summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_something_that_was_never_there()
    {
        var employer = await MemberAsync();
        var seeker = await MemberAsync();

        var (page, job) = await JobAsync(employer, "Boat builder", Street);

        await AskToBeDeletedAsync(employer);

        await AnswersAsForNothingAsync(seeker.Client, Root + "/{0}", job);
        await AnswersAsForNothingAsync(seeker.Client, Root + "/employers/{0}", page);
    }

    private static async Task CandidateAsync(WaitingTestMember member) =>
        await PostAsync(member, $"{Root}/candidate/profile", new { headline = "Reliable", countryCode = Country });

    private static async Task SaveAsync(WaitingTestMember seeker, Guid job)
    {
        await CandidateAsync(seeker);
        await DataAsync(await seeker.Client.PutAsJsonAsync($"{Root}/{job}/save", new { }, JsonOptions));
    }
}
