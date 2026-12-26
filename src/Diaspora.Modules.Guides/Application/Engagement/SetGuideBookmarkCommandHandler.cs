using Diaspora.Application.Abstractions;
using Diaspora.Modules.Guides.Application.Services;
using Diaspora.Modules.Guides.Domain.Errors;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.SharedKernel.Results;

using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.Modules.Guides.Application.Engagement;

/// <summary>
/// Saves or unsaves a guide, through Community.
/// <para>
/// A guide is saved by whoever may open it — saving one that was hidden five minutes ago would
/// create a bookmark the saved-collections screen can never render. Taking one off the list asks
/// nothing about the guide: the list is the member's own, and the guide may have closed since.
/// </para>
/// <para>
/// The guide's own bookmark counter is deliberately not touched here. Community owns the fact,
/// and the rollup is applied from its event — a handler that incremented the counter itself
/// would double-count the moment that event arrived.
/// </para>
/// </summary>
public sealed class SetGuideBookmarkCommandHandler : ICommandHandler<SetGuideBookmarkCommand>
{
    private readonly IGuideReader _guides;
    private readonly GuideBookmarkService _bookmarks;
    private readonly GuideAuthorizationService _authorization;

    public SetGuideBookmarkCommandHandler(
        IGuideReader guides,
        GuideBookmarkService bookmarks,
        GuideAuthorizationService authorization)
    {
        _guides = guides;
        _bookmarks = bookmarks;
        _authorization = authorization;
    }

    public async Task<Result> Handle(
        SetGuideBookmarkCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure(caller.Error);
        }

        var guideId = GuideId.From(command.GuideId);

        if (!command.IsSaved)
        {
            return await _bookmarks.RemoveAsync(guideId, caller.Value, cancellationToken);
        }

        var guide = await _guides.GetForReadAsync(guideId, cancellationToken);

        return guide is not null && await _authorization.CanSeeAsync(guide, cancellationToken)
            ? await _bookmarks.SaveAsync(guideId, caller.Value, cancellationToken)
            : Result.Failure(GuideErrors.NotFound);
    }
}
