using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Diaspora.ArchitectureTests;

/// <summary>
/// Something fires every trigger that the catalogue offers.
/// <para>
/// <c>savedSearch.newMatch</c> and <c>savedSearch.availabilityChanged</c> were offered from Phase 18 and fired by
/// nothing until 24 Dec 2026. The app has two ready-made automations on the first, for a new home and a new job.
/// Members switched them on and heard nothing. <c>AutomationCatalogTests</c> asks whether the contract a trigger
/// names exists, and these two name none, because five modules feed them.
/// </para>
/// <para>
/// So this one asks about the code: whether a trigger's key is written where the engine is called. Source rather
/// than reflection, because the key is a string and no type carries it.
/// </para>
/// </summary>
public sealed class AutomationTriggerFiringArchitectureTests
{
    private const string Application = "src/Diaspora.Modules.Automation/Application/";

    /// <summary>
    /// The ways into the engine: a context built for it, one automation run by itself, and a date that fires when it
    /// comes round.
    /// </summary>
    private static readonly string[] WaysIn = ["Context", "RunOneAsync", "ArmAsync"];

    [Fact]
    public void Something_fires_every_available_trigger()
    {
        var fired = FiredKeys();

        Available()
            .Where(trigger => !HasAWayInOfItsOwn(trigger))
            .Select(trigger => trigger.Key)
            .Where(key => !fired.Contains(key))
            .Should().BeEmpty(
                "a member can switch on an automation with such a trigger, and it never runs. Fire it, or say in the "
                + "catalogue that it is not available");
    }

    /// <summary>
    /// A person runs the first and the member's own schedule the second, so nothing names their keys. A third is a
    /// decision, and not something this test finds out for itself.
    /// </summary>
    [Fact]
    public void Two_triggers_have_a_way_in_of_their_own()
    {
        Available()
            .Where(HasAWayInOfItsOwn)
            .Select(trigger => trigger.Key)
            .Should().BeEquivalentTo("manual.run", "creator.performanceThreshold");
    }

    private static IEnumerable<TriggerCatalogEntry> Available() =>
        AutomationCatalog.Triggers.Values
            .Where(trigger => trigger.IsAvailable)
            .OrderBy(trigger => trigger.Key, StringComparer.Ordinal);

    private static bool HasAWayInOfItsOwn(TriggerCatalogEntry trigger) =>
        trigger.Delivery switch
        {
            AutomationTriggerDelivery.Manual => true,
            AutomationTriggerDelivery.Schedule => !AutomationCatalog.SubjectHorizonTriggers.Contains(trigger.Key),
            _ => false
        };

    /// <summary>
    /// Every trigger key written as a string in a file that calls the engine. The gallery of templates names some
    /// as well, and offering one is not firing it.
    /// </summary>
    private static HashSet<string> FiredKeys()
    {
        var files = SourceTree.ProductionFiles
            .Where(file => file.Path.StartsWith(Application, StringComparison.Ordinal))
            .Where(file => Calls(file.Root))
            .ToArray();

        files.Should().NotBeEmpty("a sweep that reads nothing finds nothing wrong");

        return files
            .SelectMany(file => file.Root.DescendantNodes().OfType<LiteralExpressionSyntax>())
            .Where(literal => literal.IsKind(SyntaxKind.StringLiteralExpression))
            .Select(literal => literal.Token.ValueText)
            .Where(text => AutomationCatalog.FindTrigger(text) is not null)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool Calls(SyntaxNode root) =>
        root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Select(call => call.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                SimpleNameSyntax name => name.Identifier.ValueText,
                _ => string.Empty
            })
            .Any(WaysIn.Contains);
}
