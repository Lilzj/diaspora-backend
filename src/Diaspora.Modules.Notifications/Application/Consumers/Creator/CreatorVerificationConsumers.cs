using Diaspora.Contracts.Creator.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Creator;

// ════════════════════════════════════════════════════════════════════════════════════════════════
// What a creator hears about their application to be a verified creator (23 Dec 2026). The app said
// they would be told, and nobody was.
//
// This is the creator programme's own check. The identity check is Trust's, and so are its messages.
// ════════════════════════════════════════════════════════════════════════════════════════════════

/// <summary>
/// The answer to an application, or the end of an approval. The state picks the message, through the
/// audience.
/// </summary>
public sealed class CreatorVerificationDecidedConsumer
    : ModuleEventConsumer<CreatorVerificationDecidedIntegrationEvent>
{
    public CreatorVerificationDecidedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Creator";

    protected override IEnumerable<NotificationTrigger> Translate(
        CreatorVerificationDecidedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var audience = integrationEvent.CurrentState switch
        {
            "Approved" => "application-approved",
            "Rejected" => RefusalOf(integrationEvent),
            "Suspended" => "verification-suspended",
            "Expired" => "verification-ended",
            _ => null
        };

        if (audience is null)
        {
            yield break;
        }

        var values = Values();
        values["endsat"] = integrationEvent.ApprovalEndsAt;

        // A refusal has already said "a reviewer" when it comes to quote them.
        values["reviewertext"] = ReviewerWords.Quote(
            integrationEvent.CurrentState == "Rejected" ? "They wrote" : "The reviewer wrote",
            [integrationEvent.Reason]);

        yield return Trigger(
            UserId.From(integrationEvent.MemberUserId),
            audience,
            integrationEvent.DecidedAt,
            values,
            subjectType: "creator-verification",
            subjectId: integrationEvent.ApplicationId.ToString());
    }

    /// <summary>
    /// A refusal can be appealed, except two: the refusal of that appeal, and one in a later year, when
    /// the appeal has been used. A message from before 23 Dec 2026 does not say, and is taken for the first.
    /// </summary>
    private static string RefusalOf(CreatorVerificationDecidedIntegrationEvent refusal) =>
        refusal.PreviousState == "AppealPending" ? "appeal-refused"
        : refusal.CanAppeal == false ? "application-refused-without-appeal"
        : "application-refused";
}

/// <summary>What a reviewer needs before they can decide, and by when if they gave a date.</summary>
public sealed class CreatorVerificationInformationRequestedConsumer
    : ModuleEventConsumer<CreatorVerificationInformationRequestedIntegrationEvent>
{
    public CreatorVerificationInformationRequestedConsumer(INotificationDispatcher dispatcher)
        : base(dispatcher) { }

    protected override string SourceModule => "Creator";

    protected override IEnumerable<NotificationTrigger> Translate(
        CreatorVerificationInformationRequestedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var values = Values();
        values["requestedtext"] = ReviewerWords.Quote("They asked for", integrationEvent.Requested);
        values["respondby"] = integrationEvent.RespondBy;

        yield return Trigger(
            UserId.From(integrationEvent.MemberUserId),
            integrationEvent.RespondBy is null ? "more-information" : "more-information-by-date",
            integrationEvent.RequestedAt,
            values,
            subjectType: "creator-verification",
            subjectId: integrationEvent.ApplicationId.ToString());
    }
}

/// <summary>A sentence that quotes a reviewer, or nothing at all when they wrote nothing.</summary>
internal static class ReviewerWords
{
    /// <summary>
    /// A reviewer can write more than a message holds, and one that is too long loses its end, which is
    /// where it says what the creator can do. The page it opens has every word.
    /// </summary>
    private const int MaxLength = 1_000;

    public static string Quote(string introduction, IReadOnlyList<string?> written)
    {
        // The sentence they are quoted in brings its own full stop.
        var words = written
            .Select(each => each?.Trim().TrimEnd('.') ?? string.Empty)
            .Where(each => each.Length > 0)
            .ToList();

        if (words.Count == 0)
        {
            return string.Empty;
        }

        // An equal share each, so that a long one does not push out the ones after it.
        var quoted = words.ConvertAll(each => $"“{Shorten(each, MaxLength / words.Count)}”");

        var list = quoted.Count == 1
            ? quoted[0]
            : $"{string.Join(", ", quoted.SkipLast(1))} and {quoted[^1]}";

        return $"{introduction}: {list}. ";
    }

    /// <summary>Cut after a word and never inside a character, with a mark that there was more.</summary>
    private static string Shorten(string words, int length)
    {
        if (words.Length <= length)
        {
            return words;
        }

        var cut = char.IsHighSurrogate(words[length - 1]) ? words[..(length - 1)] : words[..length];
        var lastSpace = cut.LastIndexOf(' ');

        return (lastSpace > length / 2 ? cut[..lastSpace] : cut).TrimEnd() + "…";
    }
}
