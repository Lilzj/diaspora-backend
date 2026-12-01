using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// What CI actually runs.
/// <para>
/// <b>A test suite CI does not run is a guardrail whose proof is wired to nothing.</b> Four of the
/// five test projects were named in <c>ci.yml</c> and <c>Diaspora.AnalyzerTests</c> was not — long
/// enough that the analyzer pack grew to twelve rules while its 67 tests never ran on a pull
/// request. The step is there now; this rule is what keeps it there, and what notices the sixth
/// project.
/// </para>
/// <para>
/// <b>The gap bit in one direction only, which is why nothing caught it.</b> A rule that fires
/// wrongly already reddens every build, because the pack's diagnostics are warnings and this
/// repository treats warnings as errors — so a bad rule announces itself everywhere at once. A
/// rule that <i>stops</i> firing is silent: delete a registration and the Release build stays
/// green, every suite passes, and the only thing that would object is the suite CI skipped.
/// Absence of a diagnostic looks exactly like compliance.
/// </para>
/// <para>
/// <b>Read as text, not as YAML.</b> This project references no YAML parser, and what is being
/// asserted is whether a path is handed to <c>dotnet test</c> — a shell string inside the step
/// whatever the structure around it. Comment lines are dropped first, so a project named only in a
/// comment cannot satisfy the rule. No comment in the workflow names a project today; the
/// exclusion is there because every step in that file carries a long explanatory comment, and a
/// commented-out invocation is the obvious way one would arrive. Proven by injecting one and
/// confirming this rule ignored it.
/// </para>
/// </summary>
public sealed class ContinuousIntegrationArchitectureTests
{
    private const string Workflow = ".github/workflows/ci.yml";

    private const string Invocation = "dotnet test ";

    private const string SecretScanIgnoreFile = ".gitleaksignore";

    /// <summary>
    /// <b>Every test project in the repository is run by CI.</b>
    /// </summary>
    /// <remarks>
    /// Equality rather than "is a subset", so this also fails when the workflow names a project
    /// that no longer exists. CI would fail by itself in that case, but it would fail with a
    /// restore error partway through a twenty-five-minute run rather than here in milliseconds,
    /// and the message would be about a missing file rather than about the rule.
    /// </remarks>
    [Fact]
    public void Every_test_project_in_the_repository_is_run_by_CI()
    {
        ProjectsInTheRepository().Should().BeEquivalentTo(
            ProjectsCiRuns(),
            "a test project CI does not run proves nothing on a pull request, and the way to "
            + "notice a sixth one being added is for this to fail");
    }

    /// <summary>
    /// <b>The secret scan runs in the job the branch ruleset requires, over every commit, with a
    /// binary whose checksum it has checked.</b> BSEC-008 item 5.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The ruleset on master requires this job by its name, so a scan in any other job would be
    /// advisory. A default checkout is one commit deep, so without <c>fetch-depth: 0</c> the scan
    /// would read one commit. Without <c>--log-opts=HEAD</c> it would read every ref the checkout
    /// fetched, branches nobody is merging included: measured on gitleaks 8.30.1, its default is
    /// every ref.
    /// </para>
    /// <para>
    /// What a file cannot show is one run's output. gitleaks exits 0 when git itself fails, so the
    /// step fails on a shallow clone, a logged error or a run that reports no commits scanned.
    /// </para>
    /// </remarks>
    [Fact]
    public void The_required_job_scans_every_commit_for_secrets()
    {
        var job = Job("build-and-test");

        // Patterns rather than substrings. The command is spelled "$RUNNER_TEMP/gitleaks" git, and
        // the step's own error message names fetch-depth: 0, which passed a substring check with the
        // setting deleted. The key has to stand on a line of its own.
        job.Should().MatchRegex("gitleaks\"? git ", "the scan belongs in the job the branch ruleset requires");
        job.Should().MatchRegex(@"(?m)^\s*fetch-depth: 0\s*$", "a default checkout is one commit deep");
        job.Should().Contain("--log-opts=HEAD", "the scan reads master plus the branch, not every ref fetched");
        job.Should().Contain("sha256sum --check", "the downloaded binary is checked against its published digest");
    }

    /// <summary>
    /// <b>Every entry in <c>.gitleaksignore</c> names one line of one commit.</b>
    /// </summary>
    /// <remarks>
    /// gitleaks also accepts an entry without its commit, <c>file:rule:line</c>, and ignores that
    /// line in every commit, commits not yet written included. Measured on 8.30.1: one such entry
    /// silenced the signing-key finding in every commit that holds it. An entry of that shape would
    /// let a real secret through the day somebody pastes one onto a line a test value once held.
    /// </remarks>
    [Fact]
    public void Every_ignored_secret_finding_names_one_line_of_one_commit()
    {
        var entries = File.ReadAllLines(Path.Combine(SourceTree.Root.FullName, SecretScanIgnoreFile))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();

        entries.Should().NotBeEmpty("the first scan found thirteen test values, and each is listed");
        entries
            .Where(entry => !Regex.IsMatch(
                entry, @"^[0-9a-f]{40}:[^:\s]+:[a-z0-9-]+:[0-9]+$", RegexOptions.None, TimeSpan.FromSeconds(5)))
            .Should().BeEmpty(
                "an entry without its commit ignores that line in every commit, including ones not yet written");
    }

    /// <summary>One job's lines from the workflow, comment lines dropped.</summary>
    private static string Job(string key)
    {
        var lines = File.ReadAllLines(Path.Combine(SourceTree.Root.FullName, Workflow));
        var start = Array.IndexOf(lines, $"  {key}:");

        start.Should().BeGreaterThanOrEqualTo(0, $"the workflow defines the job {key}");

        return string.Join('\n', lines
            .Skip(start + 1)
            .TakeWhile(line => !Regex.IsMatch(line, @"^  [A-Za-z0-9_-]+:\s*$", RegexOptions.None, TimeSpan.FromSeconds(5)))
            .Where(line => !line.TrimStart().StartsWith('#')));
    }

    /// <summary>Every <c>.csproj</c> under <c>tests/</c>, repository-relative with forward slashes.</summary>
    private static List<string> ProjectsInTheRepository()
    {
        var root = SourceTree.Root.FullName;

        return
        [
            .. Directory
                .EnumerateFiles(Path.Combine(root, "tests"), "*.csproj", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(path => !path.Contains("/bin/", StringComparison.Ordinal)
                    && !path.Contains("/obj/", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
        ];
    }

    /// <summary>Every project handed to <c>dotnet test</c> by the workflow, comments excluded.</summary>
    private static List<string> ProjectsCiRuns()
    {
        var found = new List<string>();

        foreach (var line in File.ReadAllLines(Path.Combine(SourceTree.Root.FullName, Workflow)))
        {
            var trimmed = line.Trim();

            if (trimmed.StartsWith('#'))
            {
                continue;
            }

            var index = trimmed.IndexOf(Invocation, StringComparison.Ordinal);

            if (index < 0)
            {
                continue;
            }

            var project = trimmed[(index + Invocation.Length)..].Split(' ')[0].Replace('\\', '/');

            if (project.EndsWith(".csproj", StringComparison.Ordinal))
            {
                found.Add(project);
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }
}
