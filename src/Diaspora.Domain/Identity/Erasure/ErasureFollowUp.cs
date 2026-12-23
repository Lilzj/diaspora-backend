using Diaspora.SharedKernel.Identity;

namespace Diaspora.Domain.Identity.Erasure;

/// <summary>Why an account that was erased is gone through again.</summary>
public enum ErasureFollowUpKind
{
    /// <summary>
    /// Something stayed until somebody had looked at it, or a module could not do its part. Asked about again every
    /// day until nothing is waiting.
    /// </summary>
    Review = 0,

    /// <summary>The time in which a complaint or a legal claim could come is over.</summary>
    Complaints = 1
}

/// <summary>
/// That an erased account has to be gone through again, and when (23 Dec 2026).
/// <para>
/// <b>What it is for.</b> A member who deletes their account is told that some things stay for a while: until a review
/// ends, or for twelve months. Nobody kept a note of that anywhere, so nothing was ever deleted when the time came.
/// This is the note.
/// </para>
/// <para>
/// <b>It says nothing about what was kept.</b> Every erased account has the one for the twelve months, whether anything
/// is behind it or not: the same two lines about safety records are said to everybody, and a note for some accounts
/// only would say what those lines do not.
/// </para>
/// <para>
/// One note of each kind for one account, so it has no identifier of its own. It goes when there is nothing left to do.
/// </para>
/// </summary>
public sealed class ErasureFollowUp
{
    public UserId UserId { get; private set; } = default!;

    public ErasureFollowUpKind Kind { get; private set; }

    public DateTimeOffset DueAt { get; private set; }

    private ErasureFollowUp() { }

    private ErasureFollowUp(UserId userId, ErasureFollowUpKind kind, DateTimeOffset dueAt)
    {
        UserId = userId;
        Kind = kind;
        DueAt = dueAt;
    }

    public static ErasureFollowUp For(UserId userId, ErasureFollowUpKind kind, DateTimeOffset dueAt)
    {
        ArgumentNullException.ThrowIfNull(userId);

        return new ErasureFollowUp(userId, kind, dueAt);
    }

    /// <summary>Something is still waiting, so the account is gone through once more at this time.</summary>
    public void AskAgainAt(DateTimeOffset dueAt) => DueAt = dueAt;
}
