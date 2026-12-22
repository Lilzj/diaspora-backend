using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The real time, until a test moves it: for what the platform does at an hour of somebody's day.
/// <para>
/// It keeps running, unlike the unit suite's <c>FakeClock</c>, because the same test signs its member in
/// over HTTP, and an access token is checked against the machine's own time. So a test makes its requests
/// first and moves the clock afterwards.
/// </para>
/// </summary>
public sealed class MovableClock : IClock
{
    private long _offsetTicks;

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks));

    public DateTimeOffset Now(string timeZoneId) =>
        TimeZoneInfo.ConvertTime(UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));

    public void MoveTo(DateTimeOffset moment) =>
        Interlocked.Exchange(ref _offsetTicks, (moment - DateTimeOffset.UtcNow).Ticks);

    /// <summary>Back to the real time, for the next test to sign in.</summary>
    public void Reset() => Interlocked.Exchange(ref _offsetTicks, 0);
}
