using Diaspora.Modules.Jobs.Application.Privacy;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Jobs.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Jobs;

/// <summary>
/// The employers a member must hand over before their account can be deleted — 21 Dec 2026. An
/// employer is an organization too: its recruiters cannot change it, add anybody or close it once its
/// only owner has gone.
/// </summary>
public sealed class EmployerOwnershipBlockersTests
{
    private static readonly DateTimeOffset Now = JobFixtures.Now;

    private readonly UserId _member = UserId.New();
    private readonly List<EmployerProfile> _employers = [];

    [Fact]
    public async Task The_only_owner_of_an_employer_with_other_members_is_refused()
    {
        var employer = Employer();
        employer.AddMember(UserId.New(), EmployerMemberRole.Recruiter, Now).IsSuccess.Should().BeTrue();

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Module.Should().Be("Jobs");
        blocker.Kind.Should().Be(AccountDeletionBlockerKind.OwnsEmployerWithMembers);
        blocker.SubjectId.Should().Be(employer.Id.Value);
        blocker.SubjectName.Should().Be("Charité Berlin");
    }

    [Fact]
    public async Task An_employer_with_a_second_owner_carries_on_without_the_member()
    {
        var employer = Employer();
        employer.AddMember(UserId.New(), EmployerMemberRole.Owner, Now).IsSuccess.Should().BeTrue();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_employer_with_nobody_else_in_it_refuses_nothing()
    {
        Employer();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_closed_employer_refuses_nothing()
    {
        var employer = Employer();
        employer.AddMember(UserId.New(), EmployerMemberRole.Recruiter, Now);
        employer.Close(_member, Now).IsSuccess.Should().BeTrue();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_recruiter_at_somebody_elses_employer_refuses_nothing()
    {
        var employer = JobFixtures.Employer(UserId.New());
        employer.AddMember(_member, EmployerMemberRole.Recruiter, Now);
        _employers.Add(employer);

        (await FindAsync()).Should().BeEmpty();
    }

    private EmployerProfile Employer()
    {
        var employer = JobFixtures.Employer(_member);
        _employers.Add(employer);
        return employer;
    }

    private Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync()
    {
        var employers = Substitute.For<IEmployerProfileRepository>();
        employers.GetForMemberAsync(_member, Arg.Any<CancellationToken>()).Returns(_employers.ToList());

        return new EmployerOwnershipBlockers(employers).FindAsync(_member.Value);
    }
}
