using Diaspora.Application.Abstractions;
using Diaspora.Modules.Notifications.Domain.Catalog;
using Diaspora.Modules.Notifications.Domain.Errors;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Notifications.Application.Preferences;

/// <summary>
/// What an unsubscribe link would stop, for the page that it opens (23 Dec 2026). It changes nothing.
/// <para>
/// Mail scanners open every link in an email before a person sees it, so opening this one may not unsubscribe
/// anybody. The page has a button instead, and says what the button does.
/// <see cref="RedeemUnsubscribeTokenCommand"/> is the button.
/// </para>
/// </summary>
[AllowAnonymous(
    "The page behind an unsubscribe link, opened from an email by somebody who has no session. It answers with " +
    "the kind of email the link is about, which the link itself says, and with nothing about the member.")]
public sealed record PreviewUnsubscribeQuery : IQuery<UnsubscribePreview>
{
    public required string Token { get; init; }
}

/// <summary>The kind of email a link would stop, by the name the settings screen has for it.</summary>
public sealed record UnsubscribePreview(string DisplayName);

/// <summary>Refuses for the same reasons as the button, so that nobody is offered one that will not work.</summary>
public sealed class PreviewUnsubscribeQueryHandler : IQueryHandler<PreviewUnsubscribeQuery, UnsubscribePreview>
{
    private readonly UnsubscribeTokenFactory _tokens;
    private readonly INotificationCategoryRepository _categories;

    public PreviewUnsubscribeQueryHandler(
        UnsubscribeTokenFactory tokens, INotificationCategoryRepository categories)
    {
        _tokens = tokens;
        _categories = categories;
    }

    public async Task<Result<UnsubscribePreview>> Handle(
        PreviewUnsubscribeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (_tokens.Redeem(query.Token) is not { } claim
            || await _categories.FindByKeyAsync(claim.CategoryKey, cancellationToken)
                is not { IsActive: true } category)
        {
            return Result.Failure<UnsubscribePreview>(NotificationErrors.UnsubscribeTokenInvalid);
        }

        return category.IsMandatory
            ? Result.Failure<UnsubscribePreview>(NotificationErrors.CategoryMandatory)
            : Result.Success(new UnsubscribePreview(category.DisplayName));
    }
}
