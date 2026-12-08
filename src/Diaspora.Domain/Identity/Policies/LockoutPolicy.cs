using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Domain.Identity.Policies;

/// <summary>
/// How aggressively repeated failed sign-ins are throttled. Passed into the
/// aggregate rather than read from configuration inside it, so the domain stays
/// free of infrastructure and the policy is trivially varied in tests.
/// <para>
/// <b>Like a phone's lock screen</b> (8 Dec 2026). <see cref="MaxFailedAttempts"/> wrong passwords
/// in a row pause signing in for the first of <see cref="Pauses"/>; once that pause is over, every
/// further wrong password pauses it again for the next, longer one, and the last repeats. It used
/// to be one flat pause after every <see cref="MaxFailedAttempts"/>, so somebody guessing got five
/// tries every quarter of an hour, all day. Now, after the first few pauses, they get one an hour.
/// </para>
/// <para>
/// A run of wrong passwords is forgotten after <see cref="ForgetFailuresAfter"/> without one, and at
/// once by a successful sign-in or a password reset. It has to outlast the longest pause, or a run
/// would be forgotten during a pause and the next would start again from the first.
/// </para>
/// </summary>
public sealed class LockoutPolicy : ValueObject
{
    /// <summary>Five tries, then 1, 5 and 15 minutes, then an hour each time; forgotten after a day.</summary>
    public static readonly LockoutPolicy Default = Create(
        5,
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1)],
        TimeSpan.FromHours(24));

    public int MaxFailedAttempts { get; }

    /// <summary>The pauses in the order they are served; the last repeats. Never empty.</summary>
    public IReadOnlyList<TimeSpan> Pauses { get; }

    public TimeSpan ForgetFailuresAfter { get; }

    private LockoutPolicy(int maxFailedAttempts, IReadOnlyList<TimeSpan> pauses, TimeSpan forgetFailuresAfter)
    {
        MaxFailedAttempts = maxFailedAttempts;
        Pauses = pauses;
        ForgetFailuresAfter = forgetFailuresAfter;
    }

    public static LockoutPolicy Create(
        int maxFailedAttempts, IReadOnlyList<TimeSpan> pauses, TimeSpan forgetFailuresAfter)
    {
        ArgumentNullException.ThrowIfNull(pauses);

        if (maxFailedAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(maxFailedAttempts), maxFailedAttempts,
                "At least one failed attempt must be permitted before lockout.");
        if (pauses.Count == 0)
            throw new ArgumentException("At least one pause is needed.", nameof(pauses));

        for (var index = 0; index < pauses.Count; index++)
        {
            if (pauses[index] <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(pauses), pauses[index],
                    "Every pause must be positive.");
            if (index > 0 && pauses[index] < pauses[index - 1])
                throw new ArgumentOutOfRangeException(nameof(pauses), pauses[index],
                    "A pause may not be shorter than the one before it.");
        }

        if (forgetFailuresAfter <= pauses[^1])
            throw new ArgumentOutOfRangeException(nameof(forgetFailuresAfter), forgetFailuresAfter,
                "Wrong passwords must be remembered for longer than the longest pause.");

        return new LockoutPolicy(maxFailedAttempts, [.. pauses], forgetFailuresAfter);
    }

    /// <summary>
    /// How long signing in pauses after the <paramref name="failedAttempts"/>-th wrong password in a
    /// row: the first pause at <see cref="MaxFailedAttempts"/>, the next at one more, and so on.
    /// </summary>
    public TimeSpan PauseAfter(int failedAttempts)
    {
        var step = Math.Max(0, failedAttempts - MaxFailedAttempts);
        return Pauses[Math.Min(step, Pauses.Count - 1)];
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return MaxFailedAttempts;
        yield return ForgetFailuresAfter;
        yield return Pauses.Count;

        foreach (var pause in Pauses)
        {
            yield return pause;
        }
    }
}
