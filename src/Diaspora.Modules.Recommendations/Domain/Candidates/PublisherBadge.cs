namespace Diaspora.Modules.Recommendations.Domain.Candidates;

/// <summary>
/// Whether the check on a publisher stands: on a landlord, a seller, an employer or an organization. Every
/// candidate they published copies it (24 Dec 2026).
/// <para>
/// <b>Kept apart from the candidates, because messages arrive out of turn.</b> What is decided about a landlord and
/// what becomes of a home are each delivered in order, but not in order with each other. A home that was published
/// while its landlord was verified can arrive after the withdrawal, and until then the landlord may have had no
/// candidate to remember the withdrawal by.
/// </para>
/// <para>
/// No name, no member and no reason: only what a badge needs.
/// </para>
/// </summary>
public sealed class PublisherBadge
{
    private PublisherBadge() { }

    /// <summary>The landlord profile, seller profile, employer profile or organization. Also the key.</summary>
    public Guid PublisherId { get; private set; }

    public bool IsVerified { get; private set; }

    /// <summary>The moment that the newest message about it speaks of, and not the one at which it arrived.</summary>
    public DateTimeOffset SaidAt { get; private set; }

    /// <summary>One that nothing has been said about yet, so that whatever is said first is the newest.</summary>
    public static PublisherBadge For(Guid publisherId) =>
        new() { PublisherId = publisherId, SaidAt = DateTimeOffset.MinValue };

    /// <summary>Takes over what a message says of the check, unless a newer one has been heard.</summary>
    public void Hear(bool isVerified, DateTimeOffset saidAt)
    {
        if (saidAt < SaidAt)
        {
            return;
        }

        IsVerified = isVerified;
        SaidAt = saidAt;
    }
}
