using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Errors;
using Diaspora.Modules.CommunityProgramme.Domain.Volunteering;
using Diaspora.Platform.Authorization;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityProgramme.Application.Services;

/// <summary>
/// Decides whether a caller may apply for a piece of volunteer work, and says why not when they may
/// not.
/// <para>
/// <b>Both halves are the server's, and the register asks for both by name:</b> <c>canApply</c> and
/// <c>cannotApplyReason</c>, "evaluated server-side and returned as a decision the client renders
/// rather than computes". The reason is a sentence rather than a code because the client prints it
/// verbatim, and a client composing its own explanation would be describing a decision it did not
/// make.
/// </para>
/// <para>
/// <b>A full opportunity does not refuse.</b> It waitlists — the kinder of the two correct answers,
/// and the register's own instruction — so being full is not among the reasons below. What decides
/// between <c>Pending</c> and <c>Waitlisted</c> is the application handler, from the counters.
/// </para>
/// </summary>
public sealed class VolunteerEligibilityService
{
    private readonly IAuthorizationSubjectAccessor _subjects;
    private readonly IClock _clock;

    public VolunteerEligibilityService(IAuthorizationSubjectAccessor subjects, IClock clock)
    {
        _subjects = subjects;
        _clock = clock;
    }

    /// <summary>What an organizer's own view says instead of an eligibility answer.</summary>
    public static string OrganizerCannotApply => "You manage this opportunity.";

    /// <summary>
    /// Why the caller cannot apply, or null when they can.
    /// <para>
    /// Ordered so the most actionable reason wins: "you have already applied" is more useful than
    /// "this closed", and both are more useful than "sign in".
    /// </para>
    /// <para>
    /// The page shows its description, and the application route refuses with it, so the two cannot
    /// give somebody different reasons.
    /// </para>
    /// </summary>
    public Error? Refusal(
        VolunteerOpportunity opportunity,
        OrganizationSummary? organization,
        VolunteerApplication? existing,
        UserId? caller)
    {
        ArgumentNullException.ThrowIfNull(opportunity);

        if (caller is null)
        {
            return CommunityProgrammeErrors.NotAuthenticated with
            {
                Description = "Sign in to volunteer."
            };
        }

        if (existing is not null && !existing.IsTerminal)
        {
            return CommunityProgrammeErrors.AlreadyApplied with
            {
                Description = existing.Status switch
                {
                    VolunteerApplicationStatus.Waitlisted => "You are on the waiting list.",
                    VolunteerApplicationStatus.Approved => "You are already taking part.",
                    _ => "You have already applied."
                }
            };
        }

        if (!opportunity.AcceptsApplications)
        {
            return CommunityProgrammeErrors.OpportunityNotOpen with
            {
                Description = opportunity.Status switch
                {
                    VolunteerOpportunityStatus.Draft => "This opportunity has not opened yet.",
                    VolunteerOpportunityStatus.Cancelled => "This opportunity was cancelled.",
                    VolunteerOpportunityStatus.Completed => "This opportunity has finished.",
                    _ => "This opportunity has closed to new applications."
                }
            };
        }

        if (opportunity.ApplicationDeadline is { } deadline && deadline <= _clock.UtcNow)
        {
            return CommunityProgrammeErrors.ApplicationDeadlinePassed;
        }

        // Before the age, so nobody is sent to verify their account for work that they cannot apply for.
        if (CommunityProgrammeAccessService.IsAway(organization))
        {
            return CommunityProgrammeErrors.NoVolunteersForNow;
        }

        // A minimum age is a fact about a member the platform does not hold: nothing on this platform
        // stores or verifies a date of birth. Rather than assume, the organizer is told to check —
        // which is what the requirement was always going to mean in practice, and which is honest
        // about what the server knows.
        if (opportunity.MinimumAge is { } age && !_subjects.Current.IsVerified)
        {
            return CommunityProgrammeErrors.VerificationRequired(age);
        }

        return null;
    }
}
