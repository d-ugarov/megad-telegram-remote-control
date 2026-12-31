using Microsoft.Extensions.Time.Testing;

namespace SmartHome.Tests.Infrastructure;

/// <summary>
/// A wall clock that can be stepped forward and back (the network corrects a machine without a clock battery) while the timers go
/// on by the monotonic clock, as on a real machine.
/// </summary>
public sealed class JumpingClock(DateTimeOffset start) : TimeProvider
{
    public FakeTimeProvider Inner { get; } = new(start);

    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => Inner.GetUtcNow() + Offset;
    public override long GetTimestamp() => Inner.GetTimestamp();
    public override long TimestampFrequency => Inner.TimestampFrequency;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => Inner.CreateTimer(callback, state, dueTime, period);
}
