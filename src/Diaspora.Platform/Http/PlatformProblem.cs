using System.Text.Json;
using Diaspora.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Diaspora.Platform.Http;

/// <summary>
/// Builds and writes the one error shape the whole platform emits.
/// <para>
/// The canonical implementation lives in the kernel, not in the host, precisely so a module
/// cannot produce a different one. The host's controllers, the exception middleware and a
/// module's minimal-API endpoints all route through here, which is what makes "every future
/// module inherits identical API behaviour" true by construction rather than by review.
/// </para>
/// </summary>
public static class PlatformProblem
{
    public const string ContentType = "application/problem+json";

    private const string TypeBaseUri = "https://diaspora.app/errors/";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The members <see cref="Enrich"/> writes on every problem, and nothing may replace.</summary>
    private static readonly HashSet<string> StandardMembers = new(StringComparer.Ordinal)
    {
        "code", "correlationId", "traceId", "timestamp"
    };

    public static ProblemDetails Create(
        HttpContext context,
        int statusCode,
        string code,
        string title,
        string? detail,
        IDictionary<string, object?>? extensions = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path,
            Type = TypeBaseUri + code.ToLowerInvariant()
        };

        Enrich(problem, context, code, extensions);
        return problem;
    }

    /// <summary>
    /// The problem document for a handler's <see cref="Error"/>: its details become extension
    /// members, and one that says how long to wait also sets the response's <c>Retry-After</c>.
    /// <para>
    /// Shared by the controllers and the minimal-API results so the two cannot disagree about it.
    /// A detail may not replace a member every problem carries, so those names are skipped.
    /// </para>
    /// </summary>
    public static ProblemDetails FromError(HttpContext context, int statusCode, string title, Error error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(error);

        Dictionary<string, object?>? extensions = null;

        foreach (var (name, value) in error.Details)
        {
            if (!StandardMembers.Contains(name))
            {
                (extensions ??= new Dictionary<string, object?>(StringComparer.Ordinal))[name] = value;
            }
        }

        if (error.RetryAfterHeaderValue() is { } retryAfter)
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        return Create(context, statusCode, error.Code, title, error.Description, extensions);
    }

    public static ValidationProblemDetails CreateValidation(
        HttpContext context,
        IDictionary<string, string[]> errors,
        string detail)
    {
        ArgumentNullException.ThrowIfNull(context);

        var problem = new ValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Validation failed",
            Detail = detail,
            Instance = context.Request.Path,
            Type = TypeBaseUri + PlatformErrorCodes.Validation.ToLowerInvariant()
        };

        Enrich(problem, context, PlatformErrorCodes.Validation, extensions: null);
        return problem;
    }

    /// <summary>
    /// Writes a problem document straight to the response, for the middleware and endpoint
    /// paths that have no <c>IActionResult</c> to return.
    /// </summary>
    public static async Task WriteAsync(
        HttpContext context,
        int statusCode,
        string code,
        string title,
        string? detail,
        IDictionary<string, object?>? extensions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Nothing useful can be said once the response has started, and trying throws —
        // which would lose the original failure behind an unrelated one.
        if (context.Response.HasStarted)
        {
            return;
        }

        var problem = Create(context, statusCode, code, title, detail, extensions);

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = ContentType;

        await context.Response.WriteAsJsonAsync(
            problem, SerializerOptions, ContentType, cancellationToken);
    }

    private static void Enrich(
        ProblemDetails problem,
        HttpContext context,
        string code,
        IDictionary<string, object?>? extensions)
    {
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = context.CorrelationId();
        problem.Extensions["traceId"] = context.TraceId();
        problem.Extensions["timestamp"] = DateTimeOffset.UtcNow.ToString("O");

        // Counted here because here is where both factories converge and where the code is already
        // in hand. Three of the platform's five launch alerts read the resulting instrument, and
        // one of them — the 429 rate — is produced by the rate limiter's rejection callback, which
        // never reaches the exception middleware. See PlatformHttpTelemetry.
        //
        // This counts a problem document being *built* rather than written. The two differ only
        // for a caller that constructs one and discards it, which nothing does today; WriteAsync's
        // own early return on a started response happens before anything is built, so a response
        // that could not be sent is not counted.
        PlatformHttpTelemetry.Record(code, problem.Status ?? 0);

        if (extensions is null)
        {
            return;
        }

        foreach (var (key, value) in extensions)
        {
            problem.Extensions[key] = value;
        }
    }
}
