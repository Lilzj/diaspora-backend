using Diaspora.Modules.Trust;
using Diaspora.Operations.Policies;
using Diaspora.Operations.Privacy;
using Diaspora.Platform.Modules;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Privacy;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.UnitTests.Operations;

/// <summary>
/// How long an erasure keeps what it keeps, and what the receipt says — 21 Dec 2026 (owner's decisions 5
/// and 6). Money records for the statutory period, read from the <c>financial.ledger</c> recovery policy
/// with seven years when nothing declares it; safety records for twelve months, from the new
/// <c>trust.complaints</c> policy, which the privacy audit now reports.
/// </summary>
public sealed class ErasureRetentionTests
{
    private const string FinancialWords =
        "Financial records are kept for 7 years, as the law requires, then deleted. They show you as a deleted member.";

    private const string ComplaintWords = "Kept for 12 months for complaints and legal claims, then deleted.";

    private const string SecurityWords =
        "Kept for 12 months in case your account was misused, then deleted. It includes the devices and internet " +
        "addresses you signed in from.";

    [Fact]
    public void The_receipt_reasons_read_as_the_owner_decided()
    {
        var retention = new PolicyErasureRetention(PlatformCatalogue());

        retention.FinancialRecordsReason.Should().Be(FinancialWords);
        retention.ComplaintsReason.Should().Be(ComplaintWords);
        retention.SecurityActivityReason.Should().Be(SecurityWords);
    }

    /// <summary>
    /// One period for both, because the owner set one for safety records. A deployment that changes it
    /// changes every sentence that names it.
    /// </summary>
    [Fact]
    public void The_security_activity_is_kept_as_long_as_the_other_safety_records()
    {
        var twoYears = new PolicyErasureRetention(new OperationalPolicyCatalog(
        [
            new PlatformOperationalPolicyContributor(),
            new Declares(new RecoveryPolicy(OperationalPolicyNames.Recovery.TrustComplaints, version: 2)
            {
                Description = "Two years.",
                RetentionPeriod = TimeSpan.FromDays(365 * 2)
            })
        ]));

        twoYears.ComplaintsReason.Should().StartWith("Kept for 24 months for complaints");
        twoYears.SecurityActivityReason.Should().StartWith("Kept for 24 months in case your account was misused");
    }

    /// <summary>
    /// The app says so where a member uploads a document: "Uploaded documents are automatically deleted from servers 30
    /// days after review finishes." Whoever changes the period changes that sentence as well.
    /// </summary>
    [Fact]
    public void What_was_sent_to_be_checked_is_kept_for_the_thirty_days_the_app_promises() =>
        PlatformCatalogue().Find<RecoveryPolicy>(OperationalPolicyNames.Recovery.TrustEvidence)!
            .RetentionPeriod.Should().Be(TimeSpan.FromDays(30));

    [Fact]
    public void The_financial_period_comes_from_the_policy_catalogue()
    {
        PolicyErasureRetention.FinancialRecordsFallback.Should().Be(TimeSpan.FromDays(365 * 7),
            "a catalogue answering seven years would otherwise be indistinguishable from the fallback");

        var accountantSaidTen = new OperationalPolicyCatalog(
        [
            new PlatformOperationalPolicyContributor(),
            new Declares(new RecoveryPolicy(OperationalPolicyNames.Recovery.FinancialLedger, version: 2)
            {
                Description = "Ten years, from the accountant.",
                RetentionPeriod = TimeSpan.FromDays(365 * 10)
            })
        ]);

        var retention = new PolicyErasureRetention(accountantSaidTen);

        retention.FinancialRecords.Should().Be(TimeSpan.FromDays(365 * 10));
        retention.FinancialRecordsReason.Should().StartWith("Financial records are kept for 10 years,");
    }

    [Fact]
    public void Without_the_policies_the_periods_fall_back_to_seven_years_and_twelve_months()
    {
        var retention = new PolicyErasureRetention(new OperationalPolicyCatalog([]));

        retention.FinancialRecords.Should().Be(TimeSpan.FromDays(365 * 7));
        retention.Complaints.Should().Be(TimeSpan.FromDays(365));
        retention.FinancialRecordsReason.Should().Be(FinancialWords);
        retention.ComplaintsReason.Should().Be(ComplaintWords);
        retention.SecurityActivityReason.Should().Be(SecurityWords);
    }

    [Fact]
    public void The_complaints_policy_keeps_safety_records_for_365_days()
    {
        var policy = PlatformCatalogue().Find<RecoveryPolicy>(OperationalPolicyNames.Recovery.TrustComplaints);

        policy.Should().NotBeNull();
        policy!.Name.Should().Be("trust.complaints");
        policy.RetentionPeriod.Should().Be(TimeSpan.FromDays(365));
        policy.Validate().Should().BeEmpty();
    }

    [Fact]
    public async Task The_privacy_audit_reports_trust_complaints_with_365_days()
    {
        var registry = new ModuleRegistry().DiscoverModules([typeof(TrustModule).Assembly]);
        using var services = new ServiceCollection().BuildServiceProvider();

        var auditor = new PrivacyAuditor(registry, services.GetRequiredService<IServiceScopeFactory>(), PlatformCatalogue());

        var entries = await auditor.AuditAsync();

        var complaints = entries.Should().ContainSingle(entry => entry.PolicyName == "trust.complaints").Subject;

        complaints.Module.Should().Be("Trust");
        complaints.RetentionPeriod.Should().Be(TimeSpan.FromDays(365));
        complaints.HasRetentionSweeper.Should().BeFalse();
        complaints.Findings.Should().Contain(finding =>
            finding.Contains("'trust.complaints' declares a retention period of 365 days", StringComparison.Ordinal));

        entries.Should().Contain(entry => entry.Module == "Trust" && entry.DataSet == "(module)",
            "the module's own entry is still there");
    }

    [Fact]
    public async Task The_privacy_audit_finds_nothing_wrong_with_a_period_that_is_kept_in_another_way_than_by_a_sweeper()
    {
        var registry = new ModuleRegistry().DiscoverModules([typeof(TrustModule).Assembly]);
        using var services = new ServiceCollection()
            .AddSingleton(new RetentionKeptElsewhere(OperationalPolicyNames.Recovery.TrustComplaints))
            .BuildServiceProvider();

        var auditor = new PrivacyAuditor(registry, services.GetRequiredService<IServiceScopeFactory>(), PlatformCatalogue());

        var complaints = (await auditor.AuditAsync())
            .Should().ContainSingle(entry => entry.PolicyName == "trust.complaints").Subject;

        complaints.RetentionPeriod.Should().Be(TimeSpan.FromDays(365), "the period is still listed");
        complaints.HasRetentionSweeper.Should().BeTrue();
        complaints.Findings.Should().NotContain(finding =>
            finding.Contains("retention period", StringComparison.Ordinal));
    }

    private static OperationalPolicyCatalog PlatformCatalogue() =>
        new([new PlatformOperationalPolicyContributor()]);

    private sealed class Declares(params OperationalPolicy[] policies) : IOperationalPolicyContributor
    {
        public string Module => "Accountant";

        public IEnumerable<OperationalPolicy> Policies => policies;
    }
}
