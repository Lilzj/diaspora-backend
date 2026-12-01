using System.Globalization;
using System.Text;
using FluentAssertions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// The pre-launch audit's seventy findings, and the rules that stop one being skipped.
/// <para>
/// <b>The audit itself is not committed.</b> <c>.gitignore</c> excludes <c>docs/</c> entirely, so
/// the nine reports of 9 November 2026 exist only in a working tree. That is the repository's
/// convention and this suite does not change it — the reports are evidence, they do not change, and
/// a reader who needs the detail opens them. What cannot live there is the <i>state</i>: which
/// findings are closed, on what proof, and what is still owed. A remediation programme whose only
/// record is deleted by <c>git clean -xdf</c> has no record.
/// </para>
/// <para>
/// So <c>PrelaunchFindings.csv</c> sits beside this file, tracked, and is read from the source tree
/// rather than copied as content — the same technique <see cref="SourceTree"/> uses, and for the
/// same reason: an edit to the ledger is visible to the next test run with no build step in between.
/// </para>
/// <para>
/// <b>These are plain <c>[Fact]</c>s, never <see cref="DocumentationFactAttribute"/>.</b> That is
/// the whole point and it is worth stating, because this repository has already paid for the
/// alternative: nineteen rules once read <c>docs/</c> and so passed vacuously on every clean
/// checkout — "every one asserting a file exists that the checkout was never going to contain, and
/// nothing they guard was checked" (<see cref="LocalDocumentation"/>). Eight rules are still gated
/// that way today. A ledger guard that skipped in CI would be worse than no guard, because it would
/// report success.
/// </para>
/// <para>
/// <b>Closure needs a test, not a sentence.</b> XC-007 — "documentation used as mechanism" — is
/// named in the audit as the root cause behind a third of its own findings: BSEC-003 is a comment
/// claiming a guardrail nobody wrote, BSEC-001 was two comments asserting the opposite of the
/// behaviour. Remediation that closed findings on prose would reproduce the defect it was fixing, so
/// <see cref="A_closed_backend_finding_names_a_test_that_exists"/> resolves the named test against
/// the source tree and fails when it does not exist.
/// </para>
/// <para>
/// <b>What this suite cannot check.</b> Thirty-three of the seventy findings live in the frontend
/// repository, which this assembly cannot see. Their evidence is recorded with a <c>frontend:</c>
/// prefix so that it reads as unverified-here rather than as a resolved reference, and it is checked
/// for shape only. That half needs an equivalent guard in its own repository; FSEC-007 and
/// FARCH-001 — no linter, no circular-dependency detection, no bundle analysis — are the reason it
/// does not have one yet.
/// </para>
/// </summary>
public sealed class PrelaunchRemediationArchitectureTests
{
    private const string LedgerPath = "tests/Diaspora.ArchitectureTests/PrelaunchFindings.csv";

    /// <summary>
    /// The audit's identifier space, declared here rather than counted from the ledger.
    /// <para>
    /// This is the anti-skip mechanism. Deleting an inconvenient row is the realistic way a finding
    /// goes missing — not forgetfulness, and not a decision anyone would defend out loud. Counting
    /// the rows and comparing them to themselves would accept that silently. These numbers come from
    /// each report's own findings table and from the index's severity summary (70 findings, 9 HIGH),
    /// and changing one is a deliberate act in tracked code.
    /// </para>
    /// </summary>
    private static readonly (string Prefix, int Count)[] Families =
    [
        ("BSEC", 13),
        ("BSOLID", 8),
        ("BBL", 7),
        ("BARCH", 9),
        ("FSEC", 11),
        ("FSOLID", 8),
        ("FBL", 7),
        ("FARCH", 7)
    ];

    /// <summary>
    /// Findings the remediation raised rather than the audit, declared the same way and for the
    /// same reason.
    /// <para>
    /// Kept apart from <see cref="Families"/> deliberately. That array's counts come from outside
    /// this repository — each report's own findings table — which is what makes it an anti-skip
    /// mechanism rather than a tautology, and folding a locally chosen number into it would blunt
    /// exactly the property it exists for. This one claims less: it only has to make deleting a row
    /// a deliberate act in tracked code, which it does.
    /// </para>
    /// </summary>
    private static readonly (string Prefix, int Count)[] RaisedDuringRemediation =
    [
        ("RMD", 9)
    ];

    /// <summary>
    /// Backend findings that close on evidence this solution cannot produce, named one at a time.
    /// <para>
    /// <see cref="A_closed_backend_finding_names_a_test_that_exists"/> demands a resolving
    /// <c>test:</c> from every backend row that leaves OPEN, and that is the right default: XC-007,
    /// the root cause behind roughly a third of the audit, is safety properties written in prose,
    /// and a closure on prose reproduces the defect it was meant to fix. What the rule could not
    /// express was a finding genuinely fixed by something no offline test can observe. RMD-002 is
    /// the first — a branch ruleset is GitHub configuration, and nothing under <c>tests/</c> can
    /// see it without a network call this suite will not make.
    /// </para>
    /// <para>
    /// So the exemption is a list rather than a loosened predicate, which is the technique this
    /// repository already uses for the 25 deprecated permission keys and ADR-020's 16 retirements.
    /// The default stays strict and each exception is a deliberate act in tracked code with its
    /// reason beside it. An exempted row must still carry a <c>probe:</c> naming what was run, and
    /// <see cref="An_exemption_from_the_test_rule_is_still_earned"/> fails the moment one stops
    /// being true — including when a test finally does exist, which retires the entry.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> ClosedWithoutATest =
        new(StringComparer.Ordinal)
        {
            ["RMD-002"] =
                "2026-11-14: a branch ruleset is repository configuration rather than code. "
                + "Verified by an unauthenticated GET of "
                + "/repos/Lilzj/diaspora-backend/rules/branches/master, which is what the probe: "
                + "entry on the row names. No test in this solution can observe it."
        };

    /// <summary>
    /// Rows this repository already names although they are still OPEN, each with what is owed.
    /// <para>
    /// <b>This is where a row says why it is still open, and until now there was nowhere.</b>
    /// <see cref="An_open_finding_carries_no_evidence_and_no_date"/> requires an OPEN row to claim
    /// nothing, which is right — evidence is for closure — and it leaves a deliberate decision to
    /// hold a row open looking exactly like an oversight. BSOLID-007 was held open for four days
    /// by a reason that belonged to BSEC-013, and nothing recorded that where a reader would find
    /// it.
    /// </para>
    /// <para>
    /// <b>An entry is not an exemption from doing the work.</b> It says the work a row has left is
    /// not this row's to do — a secret to rotate, a collector to stand up, another row's fix — so
    /// the identifier goes on appearing in code while the row stays open. Every other open row
    /// that code names is remediation which landed and was never credited, which is what
    /// <see cref="An_open_backend_finding_is_not_one_the_repository_has_already_answered"/>
    /// exists to catch.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> StillOpenThoughNamed =
        new(StringComparer.Ordinal)
        {
            ["BSEC-013"] =
                "The first of the audit's two alternatives landed on 19 November: the issuer is "
                + "retired at error level and nothing registers it. The row's second clause is "
                + "still true though — a service token signed with the member key is accepted "
                + "and skips every live-state check. Its fix was to arrive with BSEC-008's "
                + "multi-key validation, keyed by kid, and on 1 December 2026 that was measured "
                + "rather than built (see BSEC-008), so nothing blocks this row now. What is owed "
                + "is a decision, and it is the owner's: give service tokens a key of their own, "
                + "or refuse them outright if no caller outside this process still sends one.",
            ["BSEC-008"] =
                "Item 3 of the remediation, multi-key validation, was measured rather than built "
                + "on 1 December 2026: replacing the key signs nobody out, because a refresh token "
                + "owes nothing to it (SigningKeyRotationTests), and the rotation this row needs is "
                + "of an exposed key, which a grace window would keep alive. The procedure is on "
                + "JwtOptions.SigningKey and beside the secret in fly.toml. Still owed, and all the "
                + "owner's: rotating the four secret classes, moving them out of the working-tree "
                + "files into Fly secrets and a secret store, confirming the probe scripts' fixture "
                + "password works nowhere reachable, and a CI secret scanner, which is a new tool "
                + "and needs authorising.",
            ["BARCH-008"] =
                "The half this repository owns landed on 9 November 2026: a Production host "
                + "refuses to start with no exporter configured, the alert catalogue is complete, "
                + "and outbound HTTP carries telemetry. What is owed is a collector to receive the "
                + "export and OpenTelemetry__OtlpEndpoint set on the deployment, and no commit in "
                + "this repository can supply either."
        };

    private static readonly string[] States =
        ["OPEN", "FIXED", "VERIFIED", "ACCEPTED", "SUPERSEDED"];

    private static readonly string[] Severities =
        ["HIGH", "MEDIUM-HIGH", "MEDIUM", "LOW-HIGH", "LOW", "INFORMATIONAL"];

    private static readonly Lazy<List<Finding>> Ledger = new(LoadLedger);

    private static readonly Lazy<Dictionary<string, HashSet<string>>> DeclaredTests =
        new(LoadDeclaredTests);

    private static readonly Lazy<List<string>> Sources = new(LoadSources);

    private static readonly Lazy<Dictionary<string, List<string>>> Mentions = new(LoadMentions);

    /// <summary>Expands a declared identifier space into the identifiers it names.</summary>
    private static HashSet<string> Identifiers((string Prefix, int Count)[] families) =>
        families
            .SelectMany(family => Enumerable
                .Range(1, family.Count)
                .Select(n => $"{family.Prefix}-{n:D3}"))
            .ToHashSet(StringComparer.Ordinal);

    // ─── The ledger holds every finding, and only those findings ────────────────────────────

    /// <summary>
    /// Every identifier the audit issued has exactly one row, and the ledger invents none.
    /// </summary>
    [Fact]
    public void Every_finding_the_audit_raised_has_exactly_one_row()
    {
        var fromTheAudit = Identifiers(Families);
        var raisedSince = Identifiers(RaisedDuringRemediation);
        var expected = fromTheAudit.Union(raisedSince).ToHashSet(StringComparer.Ordinal);

        var actual = Ledger.Value.Select(finding => finding.Id).ToList();

        actual.Should().OnlyHaveUniqueItems("a finding tracked twice can be closed once and left open once");

        fromTheAudit.Should().HaveCount(70, "the index's severity summary");

        fromTheAudit.Except(actual).Should().BeEmpty(
            "a finding with no row is a finding nobody is accounting for — restore the row rather "
            + "than the count, and if the audit genuinely retired it, record it as SUPERSEDED with "
            + "a date and a reason");

        raisedSince.Except(actual).Should().BeEmpty(
            "a finding is no less deleted for having been raised by the remediation rather than "
            + "by the audit");

        actual.Except(expected).Should().BeEmpty(
            "{0} tracks what the audit raised and what remediation raised, and this is neither",
            LedgerPath);

        actual.Should().HaveCount(fromTheAudit.Count + raisedSince.Count);
    }

    /// <summary>
    /// The nine HIGH findings and all eight launch blockers are still accounted for.
    /// <para>
    /// Severity is the field most likely to be quietly softened under schedule pressure, and the
    /// blocker numbering is what the launch decision is actually made against.
    /// </para>
    /// </summary>
    [Fact]
    public void The_nine_high_findings_and_all_eight_launch_blockers_are_present()
    {
        var fromTheAudit = Identifiers(Families);

        Ledger.Value
            .Where(finding => fromTheAudit.Contains(finding.Id))
            .Where(finding => finding.Severity == "HIGH")
            .Should().HaveCount(9, "the index records nine HIGH findings across eight distinct issues");

        Ledger.Value
            .Where(finding => finding.Blocker is not null)
            .Select(finding => finding.Blocker!.Value)
            .Distinct()
            .OrderBy(blocker => blocker)
            .Should().Equal([1, 2, 3, 4, 5, 6, 7, 8],
                "the eight numbered launch blockers in the index's section 4");
    }

    /// <summary>Every field carries a value this suite and a human can both read.</summary>
    [Fact]
    public void Every_row_is_well_formed()
    {
        var ledger = Ledger.Value;

        ledger.Where(finding => !States.Contains(finding.State, StringComparer.Ordinal))
            .Select(finding => $"{finding.Id}={finding.State}")
            .Should().BeEmpty("a state outside {0} is not a state anything can act on",
                string.Join("/", States));

        ledger.Where(finding => !Severities.Contains(finding.Severity, StringComparer.Ordinal))
            .Select(finding => $"{finding.Id}={finding.Severity}")
            .Should().BeEmpty("severity comes from the owning report's findings table");

        ledger.Where(finding => finding.Wave is < 0 or > 4)
            .Select(finding => $"{finding.Id}={finding.Wave}")
            .Should().BeEmpty("the roadmap has five waves, 0 to 4");

        ledger.Where(finding => finding.Repo is not ("backend" or "frontend"))
            .Select(finding => $"{finding.Id}={finding.Repo}")
            .Should().BeEmpty("the audit covered two repositories and a finding belongs to one");

        ledger.Where(finding => finding.Title.Length < 20)
            .Select(finding => finding.Id)
            .Should().BeEmpty("a row nobody can read without opening the report will not be read");
    }

    // ─── Closure requires evidence ──────────────────────────────────────────────────────────

    /// <summary>
    /// An OPEN finding claims nothing. The reverse of the closure rule, and the cheaper half: a row
    /// carrying evidence while still OPEN is a closure somebody forgot to finish recording.
    /// </summary>
    [Fact]
    public void An_open_finding_carries_no_evidence_and_no_date()
    {
        Ledger.Value
            .Where(finding => finding.State == "OPEN")
            .Where(finding => finding.Evidence.Length > 0 || finding.Decided.Length > 0)
            .Select(finding => finding.Id)
            .Should().BeEmpty(
                "this row is OPEN but already names evidence or a date — either the fix landed and "
                + "the state was never advanced, or the evidence belongs to a different finding");
    }

    /// <summary>
    /// Anything no longer OPEN says what settled it and when.
    /// <para>
    /// The date is not bookkeeping. The outbox lesson in this repository was that a closure recorded
    /// only in the phase that performed it becomes invisible to everyone who reads the finding
    /// later; a dated row is the annotation that survives.
    /// </para>
    /// </summary>
    [Fact]
    public void A_finding_that_is_no_longer_open_records_evidence_and_the_date_it_changed()
    {
        var closed = Ledger.Value.Where(finding => finding.State != "OPEN").ToList();

        closed.Should().NotBeEmpty("BSEC-001 was closed on 9 November 2026");

        closed.Where(finding => finding.Evidence.Length == 0)
            .Select(finding => $"{finding.Id} ({finding.State})")
            .Should().BeEmpty("a state change with no evidence is the prose closure XC-007 names");

        closed.Where(finding => !IsIsoDate(finding.Decided))
            .Select(finding => $"{finding.Id}={finding.Decided}")
            .Should().BeEmpty("Decided is the yyyy-MM-dd date this row last changed state");

        closed.Where(finding => finding.State == "ACCEPTED")
            .Where(finding => !finding.Evidence.StartsWith("decision:", StringComparison.Ordinal))
            .Select(finding => finding.Id)
            .Should().BeEmpty(
                "ACCEPTED means somebody with the authority to carry the risk decided to carry it, "
                + "so the evidence is the decision and its compensating control — see the index's "
                + "Wave 0 item 4, which asks exactly this of BSEC-007");

        closed.Where(finding => finding.State == "SUPERSEDED")
            .Where(finding => !finding.Evidence.StartsWith("superseded:", StringComparison.Ordinal))
            .Select(finding => finding.Id)
            .Should().BeEmpty(
                "re-reading a finding legitimately changes its classification — PSR-1 re-read six "
                + "debt items and reclassified four — but the reason has to be written down, or the "
                + "row is indistinguishable from one that was dropped");
    }

    /// <summary>
    /// A closed backend finding names a test, and the test exists.
    /// <para>
    /// This is XC-007 turned into a rule the build can apply. BSEC-001 set the standard: twenty-one
    /// tests for a mechanism that had none, after two comments had asserted the opposite of its
    /// behaviour for a phase. Resolved against the source tree rather than by reflection, because
    /// the evidence lives in sibling test projects this assembly deliberately does not reference.
    /// </para>
    /// <para>
    /// A finding in a state other than FIXED or VERIFIED — ACCEPTED, SUPERSEDED — is not closed by
    /// code at all, and its evidence uses the <c>decision:</c> or <c>superseded:</c> prefix,
    /// checked for shape only. That is a narrower exemption than it looks: it still requires a
    /// date, and it still requires somebody to have written what was done.
    /// </para>
    /// <para>
    /// <b>Corrected 14 November 2026.</b> This paragraph used to say that a backend finding which
    /// genuinely could not be closed by a test could use <c>probe:</c> instead. The code never did
    /// that — the predicate below bound every backend row in FIXED or VERIFIED, with no way out —
    /// and the gap surfaced the first time a backend finding was fixed by something outside the
    /// repository. <b>A comment asserting a guarantee the code does not have is XC-007 itself</b>,
    /// which makes it a poor thing to find in the suite written to enforce against it. The
    /// exemption now exists, narrowly and by name, in <see cref="ClosedWithoutATest"/>.
    /// </para>
    /// </summary>
    [Fact]
    public void A_closed_backend_finding_names_a_test_that_exists()
    {
        var unresolved = new List<string>();

        foreach (var finding in Ledger.Value.Where(IsClosedByCode))
        {
            var references = finding.Evidence
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            if (finding.Repo == "backend"
                && !references.Exists(IsTestReference)
                && !ClosedWithoutATest.ContainsKey(finding.Id))
            {
                unresolved.Add(
                    $"{finding.Id}: {finding.State} with no test: reference ({finding.Evidence})");
                continue;
            }

            unresolved.AddRange(references
                .Where(IsTestReference)
                .Where(reference => !Resolves(reference))
                .Select(reference => $"{finding.Id}: {reference} does not exist under tests/"));

            unresolved.AddRange(references
                .Where(reference => !IsKnownEvidenceForm(reference))
                .Select(reference => $"{finding.Id}: {reference} is not a recognised evidence form"));
        }

        unresolved.Should().BeEmpty(
            "a finding closes on something that executes, or it does not close. Evidence is "
            + "semicolon-separated and each entry is test:Type, test:Type.Method, probe:what-was-run, "
            + "decision:what-was-decided, superseded:why, or frontend:where — and a backend finding "
            + "in FIXED or VERIFIED needs at least one test: that resolves, unless it is named in "
            + "ClosedWithoutATest");
    }

    /// <summary>
    /// An exemption from the test rule stays earned, or it fails here rather than going quiet.
    /// <para>
    /// An exemption list is only safe while it expires. This one does: an entry has to name a row
    /// that exists, is closed by code, is a backend row, carries a <c>probe:</c> saying what was
    /// run, and does <b>not</b> name a test — because the day a test exists, the reason for the
    /// exemption is gone and the entry should go with it. Each of those failing is louder than the
    /// entry quietly outliving its justification, which is how exemption lists normally rot.
    /// </para>
    /// </summary>
    [Fact]
    public void An_exemption_from_the_test_rule_is_still_earned()
    {
        var problems = new List<string>();

        foreach (var (id, reason) in ClosedWithoutATest)
        {
            var finding = Ledger.Value.Find(candidate => candidate.Id == id);

            if (finding is null)
            {
                problems.Add($"{id}: exempted here but absent from the ledger");
                continue;
            }

            if (!IsClosedByCode(finding))
            {
                problems.Add(
                    $"{id}: exempted here but {finding.State} — an exemption is for a closure");
            }

            if (finding.Repo != "backend")
            {
                problems.Add(
                    $"{id}: exempted here but Repo is {finding.Repo}, and the rule it is exempt "
                    + "from binds backend rows only");
            }

            var references = finding.Evidence
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            if (!references.Exists(reference =>
                    reference.StartsWith("probe:", StringComparison.Ordinal)))
            {
                problems.Add(
                    $"{id}: exempted from naming a test and names no probe: either, so it closes "
                    + "on nothing");
            }

            if (references.Exists(IsTestReference))
            {
                problems.Add(
                    $"{id}: names a test: after all, so this exemption is stale — delete the entry "
                    + "and let the rule apply");
            }

            if (reason.Length < 40)
            {
                problems.Add($"{id}: the exemption carries no reason worth reading");
            }
        }

        problems.Should().BeEmpty(
            "an exemption from XC-007's rule is a deliberate act with a reason, and it retires "
            + "itself the moment a test can do the job instead");
    }

    // ─── A state can be well-formed and still be untrue ─────────────────────────────────────

    /// <summary>
    /// An OPEN backend row is not one this repository has already answered.
    /// <para>
    /// <b>This is the direction the suite was missing, and it cost four days.</b> BSOLID-007 asks
    /// whether three declared capabilities have a consumer. All three were answered on 19
    /// November 2026 — the service-token issuer retired at error level and deregistered, the
    /// step-up purpose live since the day after the audit, the third marked correct by the audit
    /// itself — and the row stayed OPEN, held there by BSEC-013's residual, which is a different
    /// row's. Nothing was forgotten and nothing was wrong except that the reason lived in no
    /// file: an OPEN row is required to claim nothing, so a decision to hold one open reads
    /// exactly like an oversight, and four days later neither could be told from the other.
    /// </para>
    /// <para>
    /// The rules either side of this one are a matched pair about a row's <i>form</i>: an OPEN row
    /// claims nothing, a closed row names evidence and a date, a closed backend row names a test
    /// that resolves. None of them asks whether the state agrees with the repository.
    /// <see cref="An_open_finding_carries_no_evidence_and_no_date"/> even names this failure in
    /// its own message — "the fix landed and the state was never advanced" — and cannot see it,
    /// because it reads the row, and the row says nothing. The detector for an unrecorded closure
    /// required somebody to have recorded it.
    /// </para>
    /// <para>
    /// <b>What stands in for "answered" is the identifier appearing in code</b>, which is weaker
    /// than proof and far stronger than nothing. Remediation in this repository always names the
    /// row it answers — in an <c>[Obsolete]</c> message, in the comment left where a registration
    /// used to be, in the docstring of the rule that replaces it — so the mention lands in the
    /// same commit as the fix, which is the commit where the ledger should have moved. A row that
    /// is genuinely open while named says so in <see cref="StillOpenThoughNamed"/>.
    /// </para>
    /// <para>
    /// Source only, never prose. <c>docs/</c> is untracked, so a mention there would make the
    /// rule pass or fail depending on whose checkout ran it; and a finding that closes on a
    /// sentence is XC-007, the root cause this suite exists not to reproduce.
    /// </para>
    /// </summary>
    [Fact]
    public void An_open_backend_finding_is_not_one_the_repository_has_already_answered()
    {
        EveryProjectContributesSource();

        var answered = Ledger.Value
            .Where(finding => finding.State == "OPEN")
            .Where(finding => finding.Repo == "backend")
            .Where(finding => !StillOpenThoughNamed.ContainsKey(finding.Id))
            .Where(finding => Mentions.Value.ContainsKey(finding.Id))
            .Select(finding =>
                $"{finding.Id}: OPEN, and named by {string.Join(", ", Mentions.Value[finding.Id])}")
            .Order(StringComparer.Ordinal)
            .ToList();

        answered.Should().BeEmpty(
            "naming a finding in code is how this repository records that the finding was acted "
            + "on, and a row left OPEN through it is remediation nobody credited. Advance the "
            + "state with evidence and a date, or say in StillOpenThoughNamed what the row "
            + "is still waiting for and whose it is:"
            + Environment.NewLine + string.Join(Environment.NewLine, answered));
    }

    /// <summary>
    /// An entry for a row the code names stays earned, or it fails here rather than going quiet.
    /// <para>
    /// The clause that carries the most weight is the one asserting the scan still finds the
    /// identifier. A scan that silently stopped seeing anything — a moved root, a separator, an
    /// extension — would let the rule above pass over every row at once, and nothing else in this
    /// suite would notice. Here it retires every entry in the same breath and names each one,
    /// which is a derived population rather than a floor: this repository has already paid once
    /// for a guard that asked only for "at least fifteen" and got seventeen with two missing.
    /// </para>
    /// </summary>
    [Fact]
    public void An_entry_for_a_row_the_code_names_is_still_earned()
    {
        var problems = new List<string>();

        foreach (var (id, reason) in StillOpenThoughNamed)
        {
            var finding = Ledger.Value.Find(candidate => candidate.Id == id);

            if (finding is null)
            {
                problems.Add($"{id}: listed here but absent from the ledger");
                continue;
            }

            if (finding.State != "OPEN")
            {
                problems.Add(
                    $"{id}: listed here but {finding.State} — this list is for rows that are "
                    + "still open, so the entry has outlived the thing it described");
            }

            if (finding.Repo != "backend")
            {
                problems.Add(
                    $"{id}: listed here but Repo is {finding.Repo}, and the rule it is listed "
                    + "against binds backend rows only");
            }

            if (!Mentions.Value.ContainsKey(id))
            {
                problems.Add(
                    $"{id}: listed here as named by this repository, and nothing names it — "
                    + "either the mention went away and the entry stayed, or the scan that looks "
                    + "for it has stopped working");
            }

            if (reason.Length < 60)
            {
                problems.Add($"{id}: the entry does not say what is still owed");
            }
        }

        problems.Should().BeEmpty(
            "a row that code names while it is open is a claim that the work left in it belongs "
            + "to somebody outside this repository, and it expires the day that stops being true");
    }

    // ─── Order ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A dependency names a row in this ledger.</summary>
    [Fact]
    public void A_blocked_by_reference_names_a_row_in_this_ledger()
    {
        var ids = Ledger.Value.Select(finding => finding.Id).ToHashSet(StringComparer.Ordinal);

        Ledger.Value
            .SelectMany(finding => finding.BlockedBy.Select(blocker => (finding.Id, blocker)))
            .Where(pair => !ids.Contains(pair.blocker))
            .Select(pair => $"{pair.Id} is blocked by {pair.blocker}, which is not a finding")
            .Should().BeEmpty();

        Ledger.Value
            .Where(finding => finding.BlockedBy.Contains(finding.Id, StringComparer.Ordinal))
            .Select(finding => finding.Id)
            .Should().BeEmpty("a finding cannot block itself");
    }

    /// <summary>
    /// Nothing is VERIFIED ahead of what it depends on.
    /// <para>
    /// The index states the one ordering rule that matters most in its own words: "1 before 2 (a
    /// limiter with a forgeable key is not a limiter)".
    /// <para>
    /// Updated 10 Nov 2026, because this paragraph used to read "BSEC-002 is not started" and that
    /// is the sentence this rule exists to outlive. Rate limiting has since been extended across
    /// the whole route table and BSEC-002 is FIXED, so the rule now has something to hold: both
    /// findings are FIXED and neither is deployed, and the first attempt to call the coverage
    /// VERIFIED will fail here until the forgeable partition key it rests on is verified too.
    /// Fixing a limiter's reach proves nothing while its key can still be chosen by the caller.
    /// </para>
    /// </para>
    /// </summary>
    [Fact]
    public void A_verified_finding_is_not_blocked_by_one_that_is_unverified()
    {
        var byId = Ledger.Value.ToDictionary(finding => finding.Id, StringComparer.Ordinal);

        Ledger.Value
            .Where(finding => finding.State == "VERIFIED")
            .SelectMany(finding => finding.BlockedBy.Select(blocker => (finding.Id, blocker)))
            .Where(pair => byId.TryGetValue(pair.blocker, out var blocker)
                && blocker.State is not ("VERIFIED" or "ACCEPTED" or "SUPERSEDED"))
            .Select(pair => $"{pair.Id} is VERIFIED but {pair.blocker} is "
                + $"{byId[pair.blocker].State}")
            .Should().BeEmpty(
                "verifying a finding whose prerequisite is unverified proves less than it appears "
                + "to — the thing it was built on can still be false");
    }

    // ─── Reading the ledger ─────────────────────────────────────────────────────────────────

    private static bool IsClosedByCode(Finding finding) =>
        finding.State is "FIXED" or "VERIFIED";

    private static bool IsTestReference(string reference) =>
        reference.StartsWith("test:", StringComparison.Ordinal);

    private static bool IsKnownEvidenceForm(string reference) =>
        reference.StartsWith("test:", StringComparison.Ordinal)
        || reference.StartsWith("probe:", StringComparison.Ordinal)
        || reference.StartsWith("decision:", StringComparison.Ordinal)
        || reference.StartsWith("superseded:", StringComparison.Ordinal)
        || reference.StartsWith("frontend:", StringComparison.Ordinal);

    private static bool Resolves(string reference)
    {
        var target = reference["test:".Length..];
        var separator = target.LastIndexOf('.');

        if (separator < 0)
        {
            return DeclaredTests.Value.ContainsKey(target);
        }

        return DeclaredTests.Value.TryGetValue(target[..separator], out var methods)
            && methods.Contains(target[(separator + 1)..]);
    }

    private static bool IsIsoDate(string value) =>
        DateOnly.TryParseExact(
            value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>
    /// The scan's population, derived rather than counted: every project under <c>src/</c> and
    /// <c>tests/</c> contributes at least one file to it.
    /// <para>
    /// A floor would not do, and this repository knows why. A rule guarded by "at least fifteen
    /// clients" was satisfied by the seventeen it could see while two were missing, because a
    /// floor cannot see a hole in its own population. A moved root, a wrong separator or a
    /// changed extension empties this corpus in exactly that way — silently, with the rule it
    /// feeds still passing over every row.
    /// </para>
    /// </summary>
    private static void EveryProjectContributesSource()
    {
        var projects = Roots()
            .SelectMany(root => root.EnumerateFiles("*.csproj", SearchOption.AllDirectories))
            .Select(file => file.DirectoryName! + Path.DirectorySeparatorChar)
            .ToList();

        projects.Should().NotBeEmpty("the solution has projects under src/ and tests/");

        projects
            .Where(project => !Sources.Value.Exists(file =>
                file.StartsWith(project, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .Should().BeEmpty(
                "a project contributing nothing to the scan is a scan that has stopped seeing "
                + "part of the repository");
    }

    private static IEnumerable<DirectoryInfo> Roots() =>
        new[] { "src", "tests" }
            .Select(name => new DirectoryInfo(Path.Combine(SourceTree.Root.FullName, name)));

    /// <summary>
    /// Every <c>.cs</c> file under <c>src/</c> and <c>tests/</c>, less this one.
    /// <para>
    /// <b>This file is excluded from its own scan, and that is load-bearing.</b> Both entries in
    /// <see cref="StillOpenThoughNamed"/> are identifiers written here, so a scan that read this
    /// file would find every listed row named by the list that lists it — an entry arguing for
    /// its own presence, which is a shape this repository has met before.
    /// </para>
    /// </summary>
    private static List<string> LoadSources()
    {
        var self = typeof(PrelaunchRemediationArchitectureTests).Name + ".cs";

        return Roots()
            .SelectMany(root => root.EnumerateFiles("*.cs", SearchOption.AllDirectories))
            .Where(file => !Excluded(file.FullName, "obj") && !Excluded(file.FullName, "bin"))
            .Where(file => !string.Equals(file.Name, self, StringComparison.Ordinal))
            .Select(file => file.FullName)
            .ToList();
    }

    private static bool Excluded(string path, string folder) =>
        path.Contains(
            Path.DirectorySeparatorChar + folder + Path.DirectorySeparatorChar,
            StringComparison.Ordinal);

    /// <summary>
    /// Which files name which finding, read as text rather than parsed.
    /// <para>
    /// A mention is an identifier in a comment far more often than it is an identifier in code —
    /// an <c>[Obsolete]</c> message, a note where a registration used to be — so a syntax tree
    /// would answer a narrower question than the one being asked.
    /// </para>
    /// </summary>
    private static Dictionary<string, List<string>> LoadMentions()
    {
        var ids = Ledger.Value.Select(finding => finding.Id).ToList();
        var mentions = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var path in Sources.Value)
        {
            var text = File.ReadAllText(path);
            var relative = Path
                .GetRelativePath(SourceTree.Root.FullName, path)
                .Replace(Path.DirectorySeparatorChar, '/');

            foreach (var id in ids.Where(id => Names(text, id)))
            {
                if (!mentions.TryGetValue(id, out var files))
                {
                    files = [];
                    mentions[id] = files;
                }

                files.Add(relative);
            }
        }

        return mentions;
    }

    /// <summary>
    /// Whether text names a finding, which needs the digit guard: BSEC-001 is a substring of
    /// BSEC-0011, and a family that reaches three figures would make that a live confusion rather
    /// than a theoretical one.
    /// </summary>
    private static bool Names(string text, string id)
    {
        for (var index = text.IndexOf(id, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(id, index + id.Length, StringComparison.Ordinal))
        {
            var after = index + id.Length;

            if (after >= text.Length || !char.IsAsciiDigit(text[after]))
            {
                return true;
            }
        }

        return false;
    }

    private static List<Finding> LoadLedger()
    {
        var path = Path.Combine(SourceTree.Root.FullName, LedgerPath);

        File.Exists(path).Should().BeTrue(
            "{0} is the remediation ledger and is tracked precisely so that it is here", LedgerPath);

        var rows = ParseCsv(File.ReadAllText(path));

        rows.Should().HaveCountGreaterThan(1, "the ledger has a header and at least one finding");

        rows[0].Should().Equal(
            ["Id", "Severity", "Wave", "Blocker", "Repo", "Title",
                "State", "BlockedBy", "Evidence", "Decided"],
            "this suite reads the columns positionally");

        return rows.Skip(1).Select(Row).ToList();
    }

    private static Finding Row(string[] fields)
    {
        fields.Should().HaveCount(10, "row '{0}' does not have ten fields", string.Join('|', fields));

        return new Finding(
            Id: fields[0],
            Severity: fields[1],
            Wave: int.Parse(fields[2], CultureInfo.InvariantCulture),
            Blocker: fields[3].Length == 0
                ? null
                : int.Parse(fields[3], CultureInfo.InvariantCulture),
            Repo: fields[4],
            Title: fields[5],
            State: fields[6],
            BlockedBy: fields[7]
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Evidence: fields[8],
            Decided: fields[9]);
    }

    /// <summary>
    /// Enough of RFC 4180 for this file: quoted fields, doubled quotes inside them, CRLF or LF.
    /// Hand-written rather than taken as a dependency, because the ledger is one file this suite
    /// owns and a parser is cheaper than a package the audit would then have to account for.
    /// </summary>
    private static List<string[]> ParseCsv(string text)
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;

        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];

            if (quoted)
            {
                if (character != '"')
                {
                    field.Append(character);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }

                continue;
            }

            switch (character)
            {
                case '"':
                    quoted = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    rows.Add([.. fields]);
                    fields.Clear();
                    break;
                default:
                    field.Append(character);
                    break;
            }
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            rows.Add([.. fields]);
        }

        return rows;
    }

    /// <summary>
    /// Every type declared under <c>tests/</c>, with its methods, parsed from source.
    /// <para>
    /// Local to this suite rather than added to <see cref="SourceTree"/>, which loads <c>src/</c>
    /// and is shared by a dozen rules that have no interest in test code.
    /// </para>
    /// </summary>
    private static Dictionary<string, HashSet<string>> LoadDeclaredTests()
    {
        var root = new DirectoryInfo(Path.Combine(SourceTree.Root.FullName, "tests"));
        var declared = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var file in root.EnumerateFiles("*.cs", SearchOption.AllDirectories))
        {
            if (file.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var syntax = CSharpSyntaxTree.ParseText(File.ReadAllText(file.FullName)).GetRoot();

            foreach (var type in syntax.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (!declared.TryGetValue(type.Identifier.ValueText, out var methods))
                {
                    methods = new HashSet<string>(StringComparer.Ordinal);
                    declared[type.Identifier.ValueText] = methods;
                }

                methods.UnionWith(type.Members
                    .OfType<MethodDeclarationSyntax>()
                    .Select(method => method.Identifier.ValueText));
            }
        }

        return declared;
    }

    private sealed record Finding(
        string Id,
        string Severity,
        int Wave,
        int? Blocker,
        string Repo,
        string Title,
        string State,
        string[] BlockedBy,
        string Evidence,
        string Decided);
}
