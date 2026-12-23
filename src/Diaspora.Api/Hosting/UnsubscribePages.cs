using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Notifications;
using Diaspora.Modules.Notifications.Application.Preferences;
using Diaspora.Modules.Notifications.Contracts.V1.Responses;
using Diaspora.SharedKernel.Results;
using MediatR;

namespace Diaspora.Api.Hosting;

/// <summary>
/// <c>/unsubscribe/{token}</c>: the page behind "Unsubscribe from these emails", and the address a mail app's own
/// unsubscribe button writes to.
/// <para>
/// <b>Why it exists.</b> Every email that may be switched off names this address twice, in its footer and in its
/// <c>List-Unsubscribe</c> header. Until 23 Dec 2026 nothing answered here, so nobody could unsubscribe. It is in
/// emails already sent (<c>Email:UnsubscribeBaseUrl</c>), so it may not move.
/// </para>
/// <para>
/// <b>Opening the page changes nothing; its button does.</b> Mail scanners open every link in a message before a
/// person sees it, as <see cref="Identity.EmailConfirmationPages"/> explains.
/// </para>
/// <para>
/// <b>The POST has two senders.</b> One is the button. The other is a mail provider's server, for somebody who
/// pressed unsubscribe in their mail app (RFC 8058). That one has no session and no cookie, follows no redirect,
/// and sends a body in either form encoding. So nothing is read from the body: the address says it all, and asking
/// twice does no harm.
/// </para>
/// <para>
/// The token is kept out of the log and the traces by <c>UnsubscribeTokenMask</c>, in Diaspora.Observability.
/// </para>
/// </summary>
internal static class UnsubscribePages
{
    /// <summary>With whatever follows, so that a link which lost its end, or all of its token, still gets a page.</summary>
    public const string Pattern = "/unsubscribe/{**token}";

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet(Pattern, async (
                string? token, HttpRequest request, ISender sender, CancellationToken cancellationToken) =>
            {
                var preview = await sender.Send(
                    new PreviewUnsubscribeQuery { Token = token ?? string.Empty }, cancellationToken);

                return preview.IsSuccess
                    ? HostPage.Form(
                        "Stop these emails?",
                        $"Press the button and Diaspora will not send you “{preview.Value.DisplayName}” emails "
                        + "any more. The notices still arrive in the app.",
                        action: request.Path.ToUriComponent(),
                        token: null,
                        label: "Unsubscribe")
                    : Refusal(preview.Error);
            })
            .AllowAnonymous()
            .ExcludeFromDescription();

        app.MapPost(Pattern, async (
                string? token, IServiceScopeFactory scopes, CancellationToken cancellationToken) =>
            {
                var result = await UnsubscribeAsync(token ?? string.Empty, scopes, cancellationToken);

                return result.IsSuccess ? Done(result.Value) : Refusal(result.Error);
            })
            // The signed token is the credential, and only the mailbox it was sent to has it.
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    /// <summary>
    /// Asks a second time when the first finds the member's settings changed under it. Somebody who presses twice
    /// sends two requests at once, and the slower one is told what the faster one did.
    /// </summary>
    private static async Task<Result<UnsubscribeResultResponse>> UnsubscribeAsync(
        string token, IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        try
        {
            return await SendAsync();
        }
        catch (Exception exception) when (exception is ConcurrencyConflictException or DuplicateRecordException)
        {
            return await SendAsync();
        }

        // Each time in a scope of its own: a failed attempt leaves its changes behind in the one it used.
        async Task<Result<UnsubscribeResultResponse>> SendAsync()
        {
            await using var scope = scopes.CreateAsyncScope();

            return await scope.ServiceProvider.GetRequiredService<ISender>().Send(
                new RedeemUnsubscribeTokenCommand { Token = token }, cancellationToken);
        }
    }

    private static HostPage Done(UnsubscribeResultResponse result) => HostPage.Link(
        "You are unsubscribed",
        $"Diaspora will not send you “{result.DisplayName}” emails any more. The notices still arrive in the app, "
        + "and you can change this there, under Settings and Notifications.",
        $"diaspora:/{result.ManageRoute}",
        "Open settings in the app",
        handOff: false);

    /// <summary>
    /// Never a 200, so that a mail provider does not tell somebody they are unsubscribed when they are not.
    /// </summary>
    private static HostPage Refusal(Error error) => error.Code switch
    {
        NotificationErrorCodes.CategoryMandatory => HostPage.Message(
            "These emails cannot be switched off",
            "They tell you about the safety of your account, or about a decision on something you posted.",
            StatusCodes.Status409Conflict),

        NotificationErrorCodes.RateLimited => HostPage.Message(
            "Please try again in a minute",
            "This link was used many times just now.",
            StatusCodes.Status429TooManyRequests),

        _ => HostPage.Message(
            "This link does not work",
            "It may be too old, or a part of it may be missing. Use the link in a newer email, or open the app and "
            + "look under Settings and Notifications.",
            StatusCodes.Status404NotFound)
    };
}
