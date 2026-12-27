using System.Reflection;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Modules.Automation.Application.Engine;
using Diaspora.Modules.Automation.Application.Mapping;
using Diaspora.Modules.Automation.Contracts.V1.Responses;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Extensibility.Actions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// The catalogue must not deny what the evaluator can do. Nor may the mark on a saved automation, nor
/// the dry run.
/// <para>
/// <b>Five conditions were reported unavailable to every member for as long as the seam existed.</b>
/// <c>walletBalance</c>, <c>subscriptionActive</c>, <c>creatorStatus</c>, <c>metricAbove</c> and
/// <c>metricBelow</c> carry <c>IsServerEvaluable: false</c> in the static catalogue — correct in
/// Wave 11, when nothing answered them. Wave 12 added <c>IAutomationConditionSource</c>, Financial,
/// Creator and Analytics each claimed it, and <c>AutomationConditionEvaluator</c> has read their
/// answers out of <c>ResolvedValues</c> ever since. The catalogue projection kept reading the static
/// flag, so <c>GET /automations/catalog</c> said "nothing in this deployment answers for it" about
/// conditions this deployment answers.
/// </para>
/// <para>
/// Two correct pieces and one stale reading between them. The checks below are that each projection
/// asks rather than assumes — because the failure mode is silent in both directions: a member never
/// offered a check that works, or offered one that cannot.
/// </para>
/// <para>
/// <b>The catalogue was corrected on 11 Sep 2026, and two more readers of the flag were missed.</b>
/// Until 23 Dec 2026 an automation with one of the five was marked partly ready when all of it worked,
/// and the dry run listed the check as a gap. All three now ask
/// <c>AutomationConditionAvailability</c>, and nobody else may read the flag.
/// </para>
/// </summary>
public sealed class AutomationCatalogTruthfulnessTests
{
    /// <summary>Every externally-sourced condition, which is the set this is about.</summary>
    private static readonly string[] ExternallySourced =
    [
        .. AutomationCatalog.Conditions.Values
            .Where(condition => condition.ExternalSource is not null)
            .Select(condition => condition.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
    ];

    [Fact]
    public void The_set_this_is_about_is_not_empty()
    {
        // A guard over an empty set passes for the wrong reason, and this one reads a catalogue that
        // could be renamed out from under it.
        ExternallySourced.Should().NotBeEmpty();
    }

    /// <summary>A claimed seam makes its condition available.</summary>
    [Fact]
    public void A_condition_whose_seam_is_claimed_is_offered()
    {
        var catalog = AutomationMapper.Catalog(Answering(ExternallySourced));

        foreach (var key in ExternallySourced)
        {
            var entry = catalog.Conditions.Single(condition => condition.Key == key);

            entry.IsAvailable.Should().BeTrue(
                "{0} is answered by a registered source, and telling a member otherwise denies them "
                + "a check the engine would have made", key);

            entry.UnavailableReason.Should().BeNull(
                "a reason attached to an available part is a sentence waiting to be rendered "
                + "somewhere it contradicts the flag beside it");
        }
    }

    /// <summary>And an unclaimed one is still refused, with its reason.</summary>
    [Fact]
    public void A_condition_whose_seam_is_unclaimed_is_refused_with_a_reason()
    {
        var catalog = AutomationMapper.Catalog(Answering([]));

        foreach (var key in ExternallySourced)
        {
            var entry = catalog.Conditions.Single(condition => condition.Key == key);

            entry.IsAvailable.Should().BeFalse(
                "no source claims {0} in this deployment", key);

            entry.UnavailableReason.Should().NotBeNullOrWhiteSpace(
                "an unavailable part without a reason is a dead end for whoever reads it");
        }
    }

    /// <summary>
    /// A condition the evaluator reads from a payload is unaffected by which seams are claimed.
    /// <para>
    /// The two halves of the dictionary are separate on purpose — a payload may never answer an
    /// externally-sourced key, and a seam has nothing to say about whether a trigger carries a
    /// country. A projection that blurred them would be undoing the control.
    /// </para>
    /// </summary>
    [Fact]
    public void A_payload_carried_condition_does_not_move_with_the_seams()
    {
        var withSources = AutomationMapper.Catalog(Answering(ExternallySourced));
        var without = AutomationMapper.Catalog(Answering([]));

        foreach (var condition in AutomationCatalog.Conditions.Values
                     .Where(condition => condition.ExternalSource is null))
        {
            var a = withSources.Conditions.Single(entry => entry.Key == condition.Key);
            var b = without.Conditions.Single(entry => entry.Key == condition.Key);

            a.IsAvailable.Should().Be(b.IsAvailable, "{0} is answered from the payload", condition.Key);
        }
    }

    /// <summary>
    /// The mark on a saved automation moves with the seams.
    /// <para>
    /// Each check is tried where every seam is claimed, and again where every seam but its own is. A
    /// mark that asked only whether anybody answers for anything would pass the first.
    /// </para>
    /// </summary>
    [Fact]
    public void The_mark_on_an_automation_moves_with_the_seams()
    {
        foreach (var key in ExternallySourced)
        {
            var automation = AnAutomationThatChecks(key);
            var claimed = AutomationMapper.ToResponse(automation, Answering(ExternallySourced));
            var unclaimed = AutomationMapper.ToResponse(automation, Answering(ExternallySourced.Except([key])));

            claimed.Support.Should().Be(
                "CONNECTED",
                "a registered source answers {0}, and the app shows any other mark as something still "
                + "being built", key);
            claimed.GapIds.Should().BeEmpty("nothing is missing from an automation that checks {0}", key);

            unclaimed.Support.Should().Be(
                "PARTIAL", "no source claims {0} in this deployment, so every run stops there", key);
            unclaimed.GapIds.Should().Equal([key], "the mark names what is missing, and only that");
        }
    }

    /// <summary>
    /// So does the dry run, in its words as well as its state.
    /// <para>
    /// The catalogue keeps "nothing in this deployment answers for it" on the five whether or not that
    /// is so. A dry run that corrected the state and still read the sentence would say both.
    /// </para>
    /// </summary>
    [Fact]
    public void The_dry_run_moves_with_the_seams_in_its_state_and_its_words()
    {
        // What it says of a check a payload carries, which no seam has any say in.
        var ordinary = TheCheckInADryRun("countAbove", Answering([]));
        ordinary.State.Should().Be("met");

        foreach (var key in ExternallySourced)
        {
            var claimed = TheCheckInADryRun(key, Answering(ExternallySourced));
            var unclaimed = TheCheckInADryRun(key, Answering(ExternallySourced.Except([key])));

            claimed.State.Should().Be("met", "a registered source answers {0}", key);
            claimed.GapId.Should().BeNull("{0} is not missing", key);
            claimed.Detail.Should().Be(
                ordinary.Detail, "{0} can be checked like any other, and the words have to say so too", key);

            unclaimed.State.Should().Be("gap", "no source claims {0} in this deployment", key);
            unclaimed.GapId.Should().Be(key);
            unclaimed.Detail.Should().Be(
                AutomationCatalog.FindCondition(key)!.UnavailableReason, "a gap says what is missing");
        }
    }

    /// <summary>
    /// A check the catalogue has since dropped is a gap, whoever still claims it.
    /// <para>
    /// A stored automation can outlive an entry, and the evaluator holds back every run that names one.
    /// </para>
    /// </summary>
    [Fact]
    public void A_check_the_catalogue_no_longer_has_is_a_gap()
    {
        const string dropped = "aCheckSinceDropped";
        var conditions = Answering([.. ExternallySourced, dropped]);

        var marked = AutomationMapper.ToResponse(AnAutomationThatChecks(dropped), conditions);
        marked.Support.Should().Be("PARTIAL");
        marked.GapIds.Should().Equal(dropped);

        var check = TheCheckInADryRun(dropped, conditions);
        check.State.Should().Be("gap");
        check.Detail.Should().NotBe(
            TheCheckInADryRun("countAbove", conditions).Detail,
            "a gap that says the platform can check it is two answers at once");
    }

    /// <summary>
    /// Nobody can ask the mapper and leave the question out.
    /// <para>
    /// It was an optional argument on the catalogue, and leaving it out said that no module answers for
    /// anything. The other two did not have it at all.
    /// </para>
    /// </summary>
    [Fact]
    public void The_mapper_cannot_be_asked_without_the_seams()
    {
        Type[] dependOnTheSeams =
        [
            typeof(AutomationCatalogResponse),
            typeof(AutomationDefinitionResponse),
            typeof(IReadOnlyList<AutomationDependencyResponse>)
        ];

        var methods = typeof(AutomationMapper)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => dependOnTheSeams.Contains(method.ReturnType))
            .ToList();

        methods.Select(method => method.ReturnType).Should().BeEquivalentTo(
            dependOnTheSeams, "there is one way to ask for each, and a second could forget to ask");

        methods.Should().OnlyContain(
            method => method.GetParameters().Any(parameter =>
                parameter.ParameterType == typeof(AutomationConditionAvailability) && !parameter.IsOptional),
            "an argument a caller can leave out is one that somebody will");
    }

    /// <summary>
    /// The flag that was misread, and the only two places that may read it.
    /// <para>
    /// <c>IsServerEvaluable</c> says that a trigger's payload carries the answer. The engine needs to
    /// know that, once it has dealt with the five. Whoever wants to tell a member what works needs the
    /// other question, and there is one place that answers it.
    /// </para>
    /// </summary>
    [Fact]
    public void Only_the_engine_and_the_one_answer_read_the_flag()
    {
        var readers = SourceTree.ProductionFiles
            .Where(file => file.Root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Any(name => name.Identifier.ValueText == nameof(ConditionCatalogEntry.IsServerEvaluable)))
            .Select(file => file.Path);

        readers.Should().BeEquivalentTo(
            [
                "src/Diaspora.Modules.Automation/Application/Engine/AutomationConditionAvailability.cs",
                "src/Diaspora.Modules.Automation/Application/Engine/AutomationConditionEvaluator.cs"
            ],
            "whether a check can be made is `AutomationConditionAvailability.WhyUnavailable`, and the "
            + "flag alone denies the five that another module answers");
    }

    /// <summary>
    /// Every key a condition source answers is a key the catalogue has.
    /// <para>
    /// A source claiming a key nobody offers is the mirror image: work wired to nothing. It would
    /// also make the check above pass over a key that never reaches a member.
    /// </para>
    /// </summary>
    [Fact]
    public void The_seam_vocabulary_and_the_catalogue_agree()
    {
        var declared = new[]
        {
            AutomationConditionKeys.WalletBalance,
            AutomationConditionKeys.SubscriptionActive,
            AutomationConditionKeys.CreatorStatus,
            AutomationConditionKeys.MetricAbove,
            AutomationConditionKeys.MetricBelow
        };

        declared.Should().BeEquivalentTo(
            ExternallySourced,
            "`AutomationConditionKeys` is what a module implements against and the catalogue is what "
            + "a member is offered; a key in one and not the other is a seam with no surface or a "
            + "surface with no seam");
    }

    /// <summary>
    /// The catalogue says for itself whether a calendar is written to, and a run asks whoever is registered.
    /// <para>
    /// So the day somebody writes an adapter, the three steps are done and still said not to be. This fails then,
    /// until the catalogue says otherwise.
    /// </para>
    /// </summary>
    [Fact]
    public void The_calendar_steps_are_available_exactly_when_something_writes_to_a_calendar()
    {
        var writers = SourceTree.ProductionFiles
            .SelectMany(file => file.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            .Where(type => type.BaseList?.Types
                .Any(parent => parent.Type.ToString().EndsWith(
                    nameof(IAutomationCalendarWriter), StringComparison.Ordinal)) == true)
            .Select(type => type.Identifier.ValueText)
            .ToList();

        writers.Should().Contain(
            nameof(NotConfiguredCalendarWriter), "a search that misses the one there is would miss the next as well");

        var steps = AutomationCatalog.Actions.Values
            .Where(action => action.Key.StartsWith("calendar.", StringComparison.Ordinal))
            .ToList();

        steps.Should().HaveCount(3).And.OnlyContain(
            action => action.IsAvailable == (writers.Count > 1),
            "these write to a calendar, or say that they cannot: {0}", string.Join(", ", writers));
    }

    /// <summary>A deployment where a module claims each of these keys, and nobody claims another.</summary>
    private static AutomationConditionAvailability Answering(IEnumerable<string> keys) =>
        new(keys.Select(key => new Source(key)));

    /// <summary>One whose every other part works, so what is said of it can only be about the check.</summary>
    private static AutomationDefinition AnAutomationThatChecks(string key)
    {
        var automation = AutomationDefinition.Create(
            AutomationOwnerKind.User,
            Guid.NewGuid(),
            "A member",
            new UserId(Guid.NewGuid()),
            "An automation with one check",
            string.Empty,
            AutomationSource.Builder,
            templateId: null,
            "manual.run",
            "{}",
            activateImmediately: false,
            DateTimeOffset.UnixEpoch,
            idempotencyKey: null);

        automation.ReplaceConditions([(null, key, "greaterThan", "1", null)]);
        automation.ReplaceActions([(null, "notify.self", "{}")]);

        return automation;
    }

    private static AutomationDependencyResponse TheCheckInADryRun(
        string key, AutomationConditionAvailability conditions) =>
        AutomationMapper.Dependencies(AnAutomationThatChecks(key), conditions)
            .Single(dependency => dependency.Kind == "condition");

    private sealed class Source(string key) : IAutomationConditionSource
    {
        public IReadOnlyList<string> Answers => [key];

        public Task<IReadOnlyDictionary<string, string?>> ReadAsync(
            AutomationConditionQuery request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException(
                "Saying whether a check can be made must not make it: the answer is a member's own figure.");
    }
}
