using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace Diaspora.Infrastructure.Identity.Options;

/// <summary>
/// Failed sign-in throttling: a few tries, then pauses that grow, like a phone's lock screen.
/// </summary>
public sealed class LockoutOptions : IValidatableObject
{
    public const string SectionName = "Identity:Lockout";

    /// <summary>How many wrong passwords in a row are allowed before signing in pauses.</summary>
    [Range(1, 20)]
    public int MaxFailedAttempts { get; set; } = 5;

    /// <summary>
    /// The pauses, in minutes and in order, separated by commas. The first follows
    /// <see cref="MaxFailedAttempts"/> wrong passwords; each wrong password after a pause ends takes
    /// the next; the last repeats. Each must be at least as long as the one before.
    /// <para>
    /// One string rather than a list on purpose: a list bound over a default appends to it rather
    /// than replacing it, and an environment variable would need one indexed key per entry.
    /// </para>
    /// </summary>
    [Required]
    public string PauseMinutes { get; set; } = "1,5,15,60";

    /// <summary>
    /// How long a run of wrong passwords is remembered without another. Must outlast the longest
    /// pause, or a run would be forgotten during one and the next pause would be the first again.
    /// </summary>
    [Range(1, 720)]
    public int ForgetFailuresAfterHours { get; set; } = 24;

    /// <summary>The pauses <see cref="PauseMinutes"/> names; empty when any entry is not a whole number of minutes from 1 to 1440.</summary>
    public IReadOnlyList<TimeSpan> Pauses()
    {
        var pauses = new List<TimeSpan>();

        foreach (var part in (PauseMinutes ?? string.Empty).Split(
                     ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
                || minutes is < 1 or > 1440)
            {
                return [];
            }

            pauses.Add(TimeSpan.FromMinutes(minutes));
        }

        return pauses;
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var pauses = Pauses();

        if (pauses.Count == 0)
        {
            yield return new ValidationResult(
                "PauseMinutes must list whole numbers of minutes from 1 to 1440, separated by commas, such as \"1,5,15,60\".",
                [nameof(PauseMinutes)]);

            yield break;
        }

        for (var index = 1; index < pauses.Count; index++)
        {
            if (pauses[index] < pauses[index - 1])
            {
                yield return new ValidationResult(
                    "Each pause in PauseMinutes must be at least as long as the one before it.",
                    [nameof(PauseMinutes)]);

                yield break;
            }
        }

        if (TimeSpan.FromHours(ForgetFailuresAfterHours) <= pauses[^1])
        {
            yield return new ValidationResult(
                "ForgetFailuresAfterHours must be longer than the longest pause in PauseMinutes.",
                [nameof(ForgetFailuresAfterHours), nameof(PauseMinutes)]);
        }
    }
}
