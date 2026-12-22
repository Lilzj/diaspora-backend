using System.Globalization;
using System.Text;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.DeepLinks;

namespace Diaspora.Modules.Notifications.Infrastructure.DeepLinks;

/// <summary>
/// Substitutes a route template and refuses anything that would leave the application.
/// <para>
/// <b>Two checks, and each stops a different thing.</b> <see cref="DeepLink.TryCreate"/> refuses
/// schemes, protocol-relative prefixes, backslashes and traversal — the shapes that turn an in-app
/// link into a browser opening somewhere else, which is phishing wearing the platform's badge. The
/// route table then refuses anything the client has no screen for, so a rule pointing at a route
/// that has not shipped costs the link rather than landing a member on nothing.
/// </para>
/// <para>
/// Substituted values are percent-encoded for the path, which matters because an identifier is not
/// always a Guid: a slug can contain a space, and a raw one would produce a route that half the
/// clients truncate.
/// </para>
/// </summary>
public sealed class DefaultDeepLinkResolver : IDeepLinkResolver
{
    public DeepLink? Resolve(
        string? routeTemplate,
        IReadOnlyDictionary<string, object?> values,
        string? entityType = null,
        string? entityId = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (string.IsNullOrWhiteSpace(routeTemplate))
        {
            return null;
        }

        var route = ScreenFor(Substitute(CurrentAddress(routeTemplate), values));

        if (!IsKnownRoute(route))
        {
            return null;
        }

        return DeepLink.TryCreate(route, entityType, entityId);
    }

    public bool IsKnownRoute(string? route)
    {
        if (string.IsNullOrWhiteSpace(route) || !route.StartsWith('/'))
        {
            return false;
        }

        foreach (var prefix in DeepLinkRouteTable.KnownPrefixes)
        {
            if (string.Equals(route, prefix, StringComparison.Ordinal))
            {
                return true;
            }

            if (route.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>What a template says, or what it means now when it was stored with an address since retired.</summary>
    private static string CurrentAddress(string routeTemplate) =>
        DeepLinkRouteTable.RetiredAddresses.GetValueOrDefault(routeTemplate.Trim(), routeTemplate);

    /// <summary>
    /// The screen for the content an address names, or the address itself when it already is one. Null for
    /// a kind of content with no screen, or when the identifier is missing.
    /// </summary>
    private static string? ScreenFor(string route)
    {
        if (!route.StartsWith(DeepLinkRouteTable.ContentAddress, StringComparison.Ordinal))
        {
            return route;
        }

        return route[DeepLinkRouteTable.ContentAddress.Length..].Split('/') is [var kind, { Length: > 0 } id]
            && DeepLinkRouteTable.ContentScreens.TryGetValue(kind, out var screen)
                ? $"{screen}/{id}"
                : null;
    }

    /// <summary>
    /// One pass, encoding each value.
    /// <para>
    /// A missing value collapses to an empty segment rather than leaving the literal token in the
    /// path. Neither <c>/guide/</c> nor <c>/guide/{guideid}</c> opens a guide; only one of them shows a
    /// member a brace.
    /// </para>
    /// </summary>
    private static string Substitute(string template, IReadOnlyDictionary<string, object?> values)
    {
        var output = new StringBuilder(template.Length + 32);
        var token = new StringBuilder(32);
        var inToken = false;

        foreach (var character in template)
        {
            if (character == '{')
            {
                inToken = true;
                token.Clear();
                continue;
            }

            if (character == '}' && inToken)
            {
                var name = token.ToString().Trim().ToLowerInvariant();

                if (values.TryGetValue(name, out var value) && value is not null)
                {
                    output.Append(Uri.EscapeDataString(
                        Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty));
                }

                inToken = false;
                token.Clear();
                continue;
            }

            if (inToken)
            {
                token.Append(character);
            }
            else
            {
                output.Append(character);
            }
        }

        return output.ToString();
    }
}
