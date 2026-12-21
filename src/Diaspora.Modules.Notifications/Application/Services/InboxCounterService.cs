using Diaspora.Modules.Notifications.Domain.Inboxes;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Services;

/// <summary>
/// Settles a member's counters, from wherever the fact happened.
/// <para>
/// <b>Every counter movement in the module goes through here.</b> The counters are maintained rather
/// than computed — see <c>UserInbox</c> for why — and a maintained counter is only correct if every
/// write path settles it. One class means one place to check when a new write path is added, and one
/// place that knows a category counter needs an identifier the first time it is touched.
/// </para>
/// <para>
/// It runs inside the same unit of work as the notification, because the badge and the message must
/// commit together: a member whose badge says one and whose inbox shows nothing has lost confidence
/// in both.
/// </para>
/// <para>
/// <b>Nothing is settled for an erased member (21 Dec 2026).</b> Deleting a notification raises an event
/// whose handler settles the counters here, and settling means "find the inbox, or make one" — so an
/// erasure that deleted a member's notifications and their inbox would have the inbox made again, by its
/// own deletions, for somebody who no longer exists. Every settlement asks first; the answer is
/// remembered for the scope, so a unit of work settling a page of messages pays for the question once.
/// </para>
/// </summary>
public sealed class InboxCounterService
{
    private readonly IUserInboxRepository _inboxes;
    private readonly IErasedMemberCheck _erased;
    private readonly IGuidGenerator _guids;

    public InboxCounterService(IUserInboxRepository inboxes, IErasedMemberCheck erased, IGuidGenerator guids)
    {
        _inboxes = inboxes;
        _erased = erased;
        _guids = guids;
    }

    public async Task RecordArrivalAsync(
        UserId userId, string categoryKey, DateTimeOffset arrivedAt,
        CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordArrival(categoryKey, _guids.NewSequentialGuid(), arrivedAt);

        _inboxes.Update(inbox);
    }

    public async Task RecordReadAsync(
        UserId userId, string categoryKey, CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordRead(categoryKey, _guids.NewSequentialGuid());

        _inboxes.Update(inbox);
    }

    public async Task RecordUnreadAsync(
        UserId userId, string categoryKey, CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordUnread(categoryKey, _guids.NewSequentialGuid());

        _inboxes.Update(inbox);
    }

    public async Task RecordArchivedAsync(
        UserId userId, string categoryKey, bool wasUnread, CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordArchived(categoryKey, _guids.NewSequentialGuid(), wasUnread);

        _inboxes.Update(inbox);
    }

    public async Task RecordUnarchivedAsync(
        UserId userId, string categoryKey, bool isUnread, CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordUnarchived(categoryKey, _guids.NewSequentialGuid(), isUnread);

        _inboxes.Update(inbox);
    }

    public async Task RecordDeletedAsync(
        UserId userId, string categoryKey, bool wasUnread, CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordDeleted(categoryKey, _guids.NewSequentialGuid(), wasUnread);

        _inboxes.Update(inbox);
    }

    public async Task RecordPinnedAsync(
        UserId userId, int delta, CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordPinned(delta);

        _inboxes.Update(inbox);
    }

    public async Task RecordStarredAsync(
        UserId userId, int delta, CancellationToken cancellationToken = default)
    {
        if (await InboxAsync(userId, cancellationToken) is not { } inbox)
        {
            return;
        }

        inbox.RecordStarred(delta);

        _inboxes.Update(inbox);
    }

    /// <summary>
    /// The member's inbox, made if it does not exist yet — unless the member has been erased, in which
    /// case there is no inbox and nothing to settle. See the class summary.
    /// </summary>
    private async Task<UserInbox?> InboxAsync(UserId userId, CancellationToken cancellationToken) =>
        await _erased.IsErasedAsync(userId.Value, cancellationToken)
            ? null
            : await _inboxes.GetOrCreateAsync(userId, cancellationToken);
}
