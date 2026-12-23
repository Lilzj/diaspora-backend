using Diaspora.Modules.Automation.Domain.Catalog;

namespace Diaspora.Modules.Automation.Application.Engine;

/// <summary>
/// Whether this deployment can make a check, and what a member is told when it cannot.
/// <para>
/// <b>Everything that says so asks here</b>: the catalogue the builder offers from, the mark on a saved
/// automation, and the dry run. Each of them used to read <c>IsServerEvaluable</c> for itself. That flag
/// means "a trigger's payload carries the answer", so it is false for the five checks another module
/// makes, and has to stay false. The catalogue was corrected on 11 Sep 2026. The other two were missed
/// until 23 Dec 2026, and called automations that worked in full partly working.
/// </para>
/// <para>
/// <b>It reads the same <see cref="IAutomationConditionSource"/> set the engine asks</b>, so what a
/// member is told and what a run does cannot disagree. A check a source claims can be made here. That
/// is no promise that every answer arrives: a source with nothing for this member, or having a bad
/// minute, still holds that run back, and <see cref="AutomationConditionEvaluator"/> says so.
/// </para>
/// </summary>
public sealed class AutomationConditionAvailability
{
    private readonly HashSet<string> _answeredByModules;

    public AutomationConditionAvailability(IEnumerable<IAutomationConditionSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        _answeredByModules = sources
            .SelectMany(source => source.Answers)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Why this deployment cannot make a check, in words for a member, or null when it can.
    /// <para>
    /// One answer rather than a flag with a sentence beside it. The catalogue keeps its reason on the
    /// five whether or not a module answers for them, so a caller that read the two apart could say a
    /// check works and that nothing answers for it.
    /// </para>
    /// </summary>
    public string? WhyUnavailable(string conditionKey)
    {
        var condition = AutomationCatalog.FindCondition(conditionKey);

        if (condition is null)
        {
            // A stored rule can name a check the catalogue has since dropped.
            return "This check is no longer one the platform can make.";
        }

        // Nothing at run time changes whether a payload carries a field, so those keep the catalogue's
        // own answer. The rest are available exactly when a module claims them.
        var available = condition.ExternalSource is null
            ? condition.IsServerEvaluable
            : _answeredByModules.Contains(condition.Key);

        return available
            ? null
            : condition.UnavailableReason ?? "The platform cannot check this yet.";
    }
}
