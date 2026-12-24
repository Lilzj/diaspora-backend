using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Platform.Messaging.Outbox.Model;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// An organisation, from asking Trust for a check to what its page then says — 22 Dec 2026.
/// <para>
/// Until this date none could become verified. Trust refused every ask, because this module did not say what
/// kind of document it was sending, and had one been approved the page would have stayed "Pending" for good:
/// nothing here listened for the answer.
/// </para>
/// <para>
/// A decision against an organisation is between the people who run it and the safety team. Every reader is
/// told what Trust stands behind; its creator, its administrators and staff are told the rest.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class OrganizationVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Root = "/api/v1/community-life/organizations";

    /// <summary>What a reader is told about a page nothing stands behind, whatever has been asked or decided.</summary>
    private static readonly Mark NothingProven = new(false, "Unverified", null);

    public OrganizationVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task An_approved_check_reads_verified_to_everybody()
    {
        var creator = await MemberAsync();
        var stranger = await MemberAsync();
        var organization = await PublishAsync(creator);

        var asked = await AskAsync(creator, organization);

        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Pending");
        (await ReadAsync(stranger, organization)).Should().Be(NothingProven, "nobody has decided anything yet");

        await DecideAsync(asked, Approve);

        foreach (var reader in new[] { creator, stranger, SignedOut() })
        {
            (await ReadAsync(reader, organization)).Should().Be(new Mark(true, "Verified", "Organization"));
        }
    }

    [Theory]
    [InlineData("Rejected")]
    [InlineData("Revoked")]
    [InlineData("Expired")]
    public async Task A_check_that_failed_is_told_to_those_who_run_it_and_to_no_other_reader(string outcome)
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var administrator = await JoinAsync(creator, organization, "Administrator");
        var member = await JoinAsync(creator, organization, "Member");

        // Asked by an administrator who did not create it, who is then told the answer too.
        var asked = await AskAsync(administrator, organization);

        if (outcome == "Rejected")
        {
            await DecideAsync(asked, Refuse);
        }
        else
        {
            await DecideAsync(asked, Approve);
            await (outcome == "Revoked" ? DecideAsync(asked, Withdraw) : LapseAsync(asked));
        }

        foreach (var reader in new[] { creator, administrator, await StaffAsync() })
        {
            (await ReadAsync(reader, organization)).Should().Be(new Mark(false, outcome, null));
        }

        foreach (var reader in new[] { member, await MemberAsync(), SignedOut() })
        {
            (await ReadAsync(reader, organization)).Should().Be(NothingProven);
        }
    }

    [Fact]
    public async Task Asking_again_after_a_refusal_opens_a_new_check()
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var refused = await AskAsync(creator, organization);
        await DecideAsync(refused, Refuse);

        var asked = await AskAsync(creator, organization);

        asked.Should().NotBe(refused, "a decided case is never looked at again");
        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Pending");

        await DecideAsync(asked, Approve);

        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Verified");
    }

    [Fact]
    public async Task Asking_twice_is_refused_while_the_first_check_is_open()
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var administrator = await JoinAsync(creator, organization, "Administrator");
        var asked = await AskAsync(creator, organization);

        // By somebody else who runs it: the check is the organisation's, not the person's.
        var again = await administrator.Client.PostAsJsonAsync(
            $"{Root}/{organization}/verification", await EvidenceAsync(administrator));

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync()).Should().Contain(CommunityLifeErrorCodes.VerificationAlreadyPending);

        await DecideAsync(asked, Approve);

        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Verified", "the first ask still stands");
    }

    [Fact]
    public async Task What_a_reviewer_asks_for_is_sent_by_asking_again()
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var administrator = await JoinAsync(creator, organization, "Administrator");
        var asked = await AskAsync(administrator, organization);

        await SendWhatWasAskedForAsync(administrator, asked, document => administrator.Client.PostAsJsonAsync(
            $"{Root}/{organization}/verification", Evidence(document)));

        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Pending", "it is with the reviewer again");

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), organization)).VerificationState.Should().Be("Verified");
    }

    /// <summary>
    /// The question went to whoever asked for the check. Everything on a check is one person's: it is in their
    /// download, and it goes with their account.
    /// </summary>
    [Fact]
    public async Task Somebody_else_who_runs_it_does_not_answer_the_reviewer()
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var administrator = await JoinAsync(creator, organization, "Administrator");
        var asked = await AskAsync(administrator, organization);
        await DecideAsync(asked, AskForMore);
        var waiting = await RecordOfAsync(asked);

        var answered = await creator.Client.PostAsJsonAsync(
            $"{Root}/{organization}/verification", await EvidenceAsync(creator));

        answered.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await answered.Content.ReadAsStringAsync()).Should().Contain(CommunityLifeErrorCodes.VerificationAlreadyPending);
        (await RecordOfAsync(asked)).Should().Equal(waiting);
    }

    /// <summary>
    /// The repair for a page stuck at "Pending" since before this module listened. Trust's own
    /// <c>reapply-outcome</c> cannot do it: it settles the member's standing and publishes no outcome.
    /// </summary>
    [Fact]
    public async Task A_decision_nobody_heard_is_repaired_by_asking_again()
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var unheard = await AskAsync(creator, organization);
        await DecideUnheardAsync(unheard);

        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Pending");

        var asked = await AskAsync(creator, organization);

        asked.Should().NotBe(unheard);
        await DecideAsync(asked, Approve);

        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Verified");
    }

    [Fact]
    public async Task An_approval_delivered_late_does_not_undo_a_withdrawal()
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var asked = await AskAsync(creator, organization);

        await DecideAsync(asked, Approve);
        var grantedAt = await StoredAsync(organization, found => found.TrustMark.DecidedAt!.Value);

        await DecideAsync(asked, Withdraw);
        await RedeliverApprovalAsync(asked, creator, "Organization", grantedAt);

        (await ReadAsync(creator, organization)).VerificationState.Should().Be("Revoked");
        (await ReadAsync(SignedOut(), organization)).Should().Be(NothingProven);
    }

    [Fact]
    public async Task A_partial_approval_earns_no_badge_until_the_rest_is_approved()
    {
        var creator = await MemberAsync();
        var organization = await PublishAsync(creator);
        var asked = await AskAsync(creator, organization);

        await DecideAsync(asked, ApproveInPart);

        (await ReadAsync(creator, organization)).VerificationState.Should().Be(
            "Unverified", "it has been decided, so it is not pending");
        (await StoredAsync(organization, found => found.TrustMark.Reason)).Should().Be(StillNeeded);

        await DecideAsync(asked, Approve);

        (await ReadAsync(SignedOut(), organization)).VerificationState.Should().Be("Verified");
    }

    /// <summary>One person asked for both, so an answer has to say which page it is about.</summary>
    [Fact]
    public async Task Two_organisations_run_by_one_person_are_checked_separately()
    {
        var creator = await MemberAsync();
        var waiting = await PublishAsync(creator);
        var approved = await PublishAsync(creator);

        await AskAsync(creator, waiting);
        await DecideAsync(await AskAsync(creator, approved), Approve);

        (await ReadAsync(creator, approved)).VerificationState.Should().Be("Verified");
        (await ReadAsync(creator, waiting)).VerificationState.Should().Be("Pending", "that case is still open");
    }

    // ── Checked more than once ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Asking again used to take the badge off at once, and any answer but a whole approval left the page without one,
    /// although the check that gave it still stood (24 Dec 2026).
    /// </summary>
    [Theory]
    [InlineData(StillOpen, false)]
    [InlineData(StillOpen, true)]
    [InlineData(Refused, false)]
    [InlineData(Refused, true)]
    [InlineData(PartlyApproved, false)]
    public async Task A_second_check_takes_nothing_from_the_first(string second, bool heardLast) =>
        await TheFirstCheckStandsAsync(await PageOfAsync(await MemberAsync()), second, heardLast);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_badge_goes_with_the_last_of_two_checks(bool firstGoesFirst) =>
        await TheLastCheckTakesTheBadgeAsync(await PageOfAsync(await MemberAsync()), firstGoesFirst);

    [Fact]
    public async Task The_order_of_the_news_changes_nothing() =>
        await TheOrderOfTheNewsChangesNothingAsync(await PageOfAsync(await MemberAsync()));

    [Fact]
    public async Task The_reviewer_of_a_second_check_is_answered_through_the_page() =>
        await TheReviewerOfASecondCheckIsAnsweredAsync(await PageOfAsync(await MemberAsync()));

    /// <summary>It comes back as a draft, and its owner publishes it once more.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_decided_while_an_organisation_is_deleted_counts(bool isApproval)
    {
        var page = await PageOfAsync(await MemberAsync());

        await ADeletedPageHearsOfItsCheckAsync(page, $"{Root}/{page.Id}", isApproval, "restore", "publish");

        (await NamesAnnouncedAsync(page.Id)).Should().NotBeEmpty().And.OnlyContain(
            name => name.StartsWith("Harbour Association", StringComparison.Ordinal),
            "it has its name while it is deleted too");
    }

    /// <summary>The name that each announcement about an organisation's badge gave it.</summary>
    private async Task<List<string>> NamesAnnouncedAsync(Guid organization)
    {
        var aboutTheBadge = typeof(OrganizationVerifiedIntegrationEvent).FullName;
        var announced = await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.EventType == aboutTheBadge && row.Payload.Contains(organization.ToString()))
            .Select(row => row.Payload)
            .ToListAsync());

        return
        [
            .. announced.Select(payload =>
                JsonSerializer.Deserialize<OrganizationVerifiedIntegrationEvent>(payload, JsonOptions)!.Name)
        ];
    }

    /// <summary>A check is the organisation's, whoever of those who run it asked for it.</summary>
    [Fact]
    public async Task The_badge_rests_on_a_check_that_somebody_else_who_runs_it_asked_for()
    {
        var creator = await MemberAsync();
        var page = await PageOfAsync(creator);
        var administrator = await JoinAsync(creator, page.Id, "Administrator");

        var first = await AskAboutAsync(page);
        await DecideAsync(first, Approve);
        await SucceededAsync(await administrator.Client.PostAsJsonAsync(
            $"{Root}/{page.Id}/verification", await EvidenceAsync(administrator)));
        var second = await NewestCheckOnAsync(page.Id);
        await DecideAsync(second, Approve);

        await DecideAsync(second, Withdraw);
        (await page.IsVerified()).Should().BeTrue("the check the creator asked for stands");

        await DecideAsync(first, Withdraw);
        (await page.IsVerified()).Should().BeFalse();
    }

    private async Task<CheckedPage> PageOfAsync(Person creator)
    {
        var organization = await PublishAsync(creator);

        return new CheckedPage(
            organization,
            creator,
            document => creator.Client.PostAsJsonAsync($"{Root}/{organization}/verification", Evidence(document)),
            async () => (await ReadAsync(SignedOut(), organization)).IsVerified);
    }

    // ── When whoever runs it is erased ───────────────────────────────────────────────────────

    /// <summary>
    /// Approved while the account of the only person running it was going, and heard of once it had gone (24 Dec 2026).
    /// The check stands and its news names the organisation, which stays without anybody to ask again.
    /// </summary>
    [Fact]
    public async Task An_organisation_whose_only_owner_is_erased_gets_no_badge_afterwards()
    {
        var owner = await MemberAsync();
        var organization = await PublishAsync(owner);
        var asked = await AskAsync(owner, organization);

        await DecideAsync(asked, Approve, meanwhile: () =>
            Factory.EraseModuleAsync(CommunityLifeModuleMetadata.Name, owner.Id));

        (await StoredAsync(organization, found => found.TrustMark)).Should().Be(CommunityLifeTrustMark.Unverified);
    }

    // ── Asking and reading ───────────────────────────────────────────────────────────────────

    /// <summary>Asks, and returns Trust's case. The route answers with the page, so the case is read from the row.</summary>
    private async Task<Guid> AskAsync(Person asker, Guid organization)
    {
        await SucceededAsync(await asker.Client.PostAsJsonAsync(
            $"{Root}/{organization}/verification", await EvidenceAsync(asker)));

        return await StoredAsync(organization, found => found.TrustMark.VerificationId!.Value);
    }

    private static async Task<Mark> ReadAsync(Person reader, Guid organization) =>
        await IdentityApiClient.ReadDataAsync<Mark>(await reader.Client.GetAsync($"{Root}/{organization}"));

    private Task<T> StoredAsync<T>(Guid organization, Func<Organization, T> read) =>
        Factory.ReadAsync(async context => read(await context.Set<Organization>()
            .SingleAsync(found => found.Id == OrganizationId.From(organization))));

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private static async Task<Guid> PublishAsync(Person creator)
    {
        var created = await IdentityApiClient.ReadDataAsync<Created>(await creator.Client.PostAsJsonAsync(Root, new
        {
            name = $"Harbour Association {Guid.NewGuid():N}",
            summary = "A body seeded for the verification tests.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London"
        }));

        await SucceededAsync(await creator.Client.PostAsJsonAsync($"{Root}/{created.OrganizationId}/publish", new { }));

        return created.OrganizationId;
    }

    /// <summary>A new member invited into the organisation in a role, who accepts.</summary>
    private async Task<Person> JoinAsync(Person creator, Guid organization, string role)
    {
        var person = await MemberAsync();

        var invited = await IdentityApiClient.ReadDataAsync<Invited>(await creator.Client.PostAsJsonAsync(
            $"{Root}/{organization}/members/invitations", new { memberUserId = person.Id, role }));

        await SucceededAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/{organization}/members/{invited.MembershipId}/decision", new { approve = true }));

        return person;
    }

    // ── Wire shapes, re-declared by hand ─────────────────────────────────────────────────────

    private sealed record Created(Guid OrganizationId);

    private sealed record Invited(Guid MembershipId);

    private sealed record Mark(bool IsVerified, string VerificationState, string? VerificationBadge);
}
