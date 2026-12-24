namespace Diaspora.Modules.CommunityLife.Domain.Policies;

/// <summary>
/// One dated slot a recurrence rule produces, before anything has been written.
/// <para>
/// Carries both the local date the rule generated it from and the two instants it resolves to,
/// because the two are needed for different things: the date is the rule's own vocabulary — an
/// exception is a date, not an instant — and the instants are what the event is stored and compared
/// on.
/// </para>
/// </summary>
/// <param name="LocalDate">The local date in the series' own time zone.</param>
/// <param name="StartsAt">The resolved start instant.</param>
/// <param name="EndsAt">The resolved end instant.</param>
public readonly record struct RecurrenceSlot(
    DateOnly LocalDate,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt);
