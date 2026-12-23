using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Serilog.Core;
using Serilog.Events;

namespace Diaspora.Observability;

/// <summary>
/// Keeps the token of an unsubscribe link out of the log and the traces (23 Dec 2026).
/// <para>
/// The link in an email is <c>/unsubscribe/{token}</c>, and whoever holds the token can switch that member's emails
/// off without signing in. A mail provider sends it as part of the address, so it cannot travel anywhere else, and
/// a log keeps the address of every request.
/// </para>
/// <para>
/// <b>On the logger, not on the request line alone.</b> The address also comes with the line about an exception and
/// with the scope the server puts around everything a request logs.
/// </para>
/// </summary>
internal sealed class UnsubscribeTokenMask : ILogEventEnricher
{
    /// <summary><c>UnsubscribePages.Pattern</c> in the API, without its token.</summary>
    private const string Address = "/unsubscribe/";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        var masked = logEvent.Properties
            .Where(property => property.Value is ScalarValue { Value: string text } && CarriesToken(text))
            .Select(property => property.Key)
            .ToList();

        foreach (var name in masked)
        {
            logEvent.AddOrUpdateProperty(new LogEventProperty(name, new ScalarValue(Address + "***")));
        }
    }

    /// <summary>The same for the trace of a request, which names its address too.</summary>
    public static void Mask(Activity activity, HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(request);

        if (CarriesToken(request.Path.Value))
        {
            activity.SetTag("url.path", Address + "***");
        }
    }

    // Whatever the case, because a route matches in any.
    private static bool CarriesToken(string? path) =>
        path?.StartsWith(Address, StringComparison.OrdinalIgnoreCase) == true && path.Length > Address.Length;
}
