using System.Text;
using Diaspora.Email;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.DeepLinks;

namespace Diaspora.Api.Hosting;

/// <summary>
/// <c>GET /open/{route}</c>: the page behind every "Open in Diaspora" button in an email.
/// <para>
/// <b>Why it exists.</b> Until 20 Oct 2026 an email's button was <c>{AppBaseUrl}{route}</c>, for
/// example <c>https://diaspora-api.fly.dev/profile/trust-center</c>. The API serves no page there,
/// so every tap on a phone landed on a 404. The button is now <c>{AppBaseUrl}/open/{route}</c>
/// (<see cref="AppOpenLink"/>). With the app installed and its App Link verified, Android opens the
/// screen directly and this page is never fetched; everywhere else this page tries
/// <c>diaspora://{route}</c> at once and shows a button for when the automatic hand-off does not fire.
/// </para>
/// <para>
/// <b>Not an open redirect.</b> The destination is always the app's own scheme, and the route must
/// pass the same two checks a notification's deep link does: <see cref="DeepLink.TryCreate"/>
/// (no scheme, no <c>//</c>, no backslash, no traversal) and the client's route table
/// (<see cref="IDeepLinkResolver.IsKnownRoute"/>). Anything else is a plain 404. Everything written
/// into the page is HTML-encoded, and the script reads the destination from the page's own link
/// rather than carrying it, so the page's policy admits it by one hash (<see cref="HostPage"/>).
/// </para>
/// <para>
/// A query string is carried over only when every character is one a URL query may hold unencoded;
/// otherwise it is dropped and the screen still opens.
/// </para>
/// <para>
/// <b>An invitation to an organization has words of its own</b>, because it is the one link here that is
/// sent to people who may not have the app (22 Dec 2026).
/// </para>
/// </summary>
internal static class AppOpenPages
{
    public const string Pattern = AppOpenLink.PathPrefix + "/{**route}";

    /// <summary>
    /// The app's screen for an invitation link, which carries the code as <c>?code=</c>. The app builds the
    /// link; see <c>InvitationLinkResponse.Code</c>.
    /// </summary>
    internal const string InvitationRoute = "community-life/invitation";

    private const int MaxQueryLength = 512;

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var download = AppLinkOptions.Read(app.ServiceProvider).DownloadLink;

        app.MapGet(Pattern, (string? route, HttpRequest request, IDeepLinkResolver resolver) =>
            {
                var deepLink = TryBuildDeepLink(route, request.QueryString.Value, resolver);

                if (deepLink is null)
                {
                    return NotFound();
                }

                return route!.Trim('/') == InvitationRoute
                    ? InvitationPage(deepLink, download)
                    : Page(deepLink, download);
            })
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    /// <summary>
    /// <c>diaspora://{route}{?query}</c>, or null when the route is not one the app can open.
    /// </summary>
    internal static string? TryBuildDeepLink(string? route, string? query, IDeepLinkResolver resolver)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            return null;
        }

        var path = "/" + route.Trim().TrimStart('/');

        if (DeepLink.TryCreate(path) is null || !resolver.IsKnownRoute(path))
        {
            return null;
        }

        // The router hands over the decoded path. Re-encode it a segment at a time so a space or a
        // quote in an identifier reaches the app as data rather than as part of the URL's syntax.
        var encoded = new StringBuilder("diaspora://");
        var segments = path.TrimStart('/').Split('/');

        for (var index = 0; index < segments.Length; index++)
        {
            if (index > 0)
            {
                encoded.Append('/');
            }

            encoded.Append(Uri.EscapeDataString(segments[index]));
        }

        if (IsSafeQuery(query))
        {
            encoded.Append(query);
        }

        return encoded.ToString();
    }

    private static bool IsSafeQuery(string? query)
    {
        if (string.IsNullOrEmpty(query) || query.Length > MaxQueryLength || query[0] != '?')
        {
            return false;
        }

        foreach (var character in query.AsSpan(1))
        {
            var allowed = char.IsAsciiLetterOrDigit(character)
                || "-._~!$&'()*+,;=:@/?%".Contains(character, StringComparison.Ordinal);

            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    private static HostPage Page(string deepLink, string? download) => HostPage.Link(
        "Opening Diaspora",
        "If Diaspora does not open by itself, press the button. "
        + (download is null
            ? "It opens on an Android phone that has the Diaspora app."
            : "If it still does not open, get or update the Diaspora app and try the link again."),
        deepLink,
        "Open Diaspora",
        handOff: true,
        GetTheApp(download));

    /// <summary>
    /// For somebody who may never have heard of Diaspora.
    /// <para>
    /// <b>It does not look the code up</b>, so it says the same about one that works and one that does not,
    /// and never whose invitation it is: without an account a link tells nothing (owner, 22 Dec 2026).
    /// </para>
    /// <para>
    /// <b>And it hands off only when somebody presses the button.</b> Where the app is missing, an automatic
    /// hand-off is an error over the words that say what to do, on an iPhone for example.
    /// </para>
    /// </summary>
    private static HostPage InvitationPage(string deepLink, string? download) => HostPage.Link(
        "You have an invitation",
        "It opens in the Diaspora app, on an Android phone. "
        + (download is null
            ? "You need a Diaspora account to answer it."
            : "If you are new to Diaspora, get the app and create your account. Then open this link again."),
        deepLink,
        "Open Diaspora",
        handOff: false,
        GetTheApp(download));

    private static (string Href, string Label)? GetTheApp(string? download) =>
        download is null ? null : (download, "Get the app");

    private static HostPage NotFound() => HostPage.Message(
        "This link cannot be opened",
        "It does not point to anything in Diaspora. Open the app and find it from there.",
        StatusCodes.Status404NotFound);
}
