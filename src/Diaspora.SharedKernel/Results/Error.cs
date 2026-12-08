using System.Globalization;

namespace Diaspora.SharedKernel.Results;

/// <summary>
/// Represents a typed error with a code, description, and error category.
/// <para>
/// <b>An error may also carry details</b> (8 Dec 2026): values a caller acts on rather than reads,
/// such as how long to wait or how many tries are left. The API writes each one into the problem
/// document beside <c>code</c>, and <see cref="RetryAfterDetail"/> into a <c>Retry-After</c> header
/// as well. Before they existed, a returned error could carry a wait only in its prose — so handlers
/// that needed the app to count down threw <c>RateLimitException</c> instead of returning a result.
/// </para>
/// </summary>
public sealed record Error(string Code, string Description, ErrorType Type = ErrorType.Failure)
{
    /// <summary>
    /// The detail holding how long to wait before trying again, in whole seconds. An error that
    /// carries it is answered with a <c>Retry-After</c> header too.
    /// </summary>
    public const string RetryAfterDetail = "retryAfter";

    private static readonly IReadOnlyDictionary<string, object> NoDetails =
        new Dictionary<string, object>(StringComparer.Ordinal);

    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.None);

    /// <summary>
    /// Values beside the description that a caller can act on. Empty for almost every error.
    /// </summary>
    public IReadOnlyDictionary<string, object> Details { get; private init; } = NoDetails;

    public static Error Validation(string code, string description) =>
        new(code, description, ErrorType.Validation);

    public static Error NotFound(string code, string description) =>
        new(code, description, ErrorType.NotFound);

    public static Error Conflict(string code, string description) =>
        new(code, description, ErrorType.Conflict);

    public static Error Unauthorized(string code, string description) =>
        new(code, description, ErrorType.Unauthorized);

    public static Error Forbidden(string code, string description) =>
        new(code, description, ErrorType.Forbidden);

    public static Error Unexpected(string code, string description) =>
        new(code, description, ErrorType.Unexpected);

    public static Error RateLimited(string code, string description) =>
        new(code, description, ErrorType.RateLimited);

    public static Error ServiceUnavailable(string code, string description) =>
        new(code, description, ErrorType.ServiceUnavailable);

    /// <summary>A copy of this error carrying one more detail, or a new value for one it has.</summary>
    public Error WithDetail(string name, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        var details = new Dictionary<string, object>(Details, StringComparer.Ordinal) { [name] = value };
        return this with { Details = details };
    }

    /// <summary>
    /// A copy of this error saying how long to wait, rounded up to whole seconds and never less
    /// than one: a <c>Retry-After</c> of zero tells a client it may try again at once.
    /// </summary>
    public Error WithRetryAfter(TimeSpan wait) =>
        WithDetail(RetryAfterDetail, Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)));

    /// <summary>
    /// The wait a <see cref="RetryAfterDetail"/> holds, as a header value; null when there is none.
    /// </summary>
    public string? RetryAfterHeaderValue() =>
        Details.TryGetValue(RetryAfterDetail, out var value) && value is int seconds
            ? seconds.ToString(CultureInfo.InvariantCulture)
            : null;

    /// <summary>
    /// Equal when the code, description, type and every detail are. Written out because the
    /// compiler's version would compare <see cref="Details"/> by reference, and two refusals with the
    /// same numbers are the same refusal.
    /// </summary>
    public bool Equals(Error? other) =>
        other is not null
        && string.Equals(Code, other.Code, StringComparison.Ordinal)
        && string.Equals(Description, other.Description, StringComparison.Ordinal)
        && Type == other.Type
        && Details.Count == other.Details.Count
        && Details.All(detail =>
            other.Details.TryGetValue(detail.Key, out var value) && object.Equals(detail.Value, value));

    public override int GetHashCode() =>
        HashCode.Combine(Code, Description, Type, Details.Count);
}
