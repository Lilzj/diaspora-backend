using Diaspora.SharedKernel.Text;

namespace Diaspora.Application.Identity.Models;

/// <summary>
/// What a member is told about their deletion, in one place so the response, the sign-in and the
/// emails cannot give the same date two ways (21 Dec 2026).
/// </summary>
public static class AccountDeletionWords
{
    /// <summary>What a sign-in that cancelled a deletion says.</summary>
    public const string WelcomeBack = "Welcome back. Your account will not be deleted.";

    /// <summary>What the member is told when the deletion is accepted.</summary>
    public static string Scheduled(DateTimeOffset scheduledFor) =>
        $"Your account will be deleted on {Day(scheduledFor)}. Sign in before then to cancel.";

    /// <summary>
    /// The day, in the house's words: "20 Jan 2027". Always with the year, because an email is often
    /// read long after it was sent.
    /// </summary>
    public static string Day(DateTimeOffset moment) =>
        DateWords.Date(DateOnly.FromDateTime(moment.UtcDateTime));

    /// <summary>The wait in whole days, as the member is told it.</summary>
    public static int Days(TimeSpan wait) => (int)Math.Ceiling(wait.TotalDays);
}
