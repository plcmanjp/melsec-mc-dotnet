namespace Melsec.Mc;

// 한 감시의 PC 수신 기준 관측값이다. 양쪽 전환을 보지 못한 첫 구간은 최단 시간에서 제외한다.
public sealed record LevelDuration(TimeSpan? Last = null, bool Partial = false, TimeSpan? Minimum = null,
    bool Interrupted = false, bool Resumed = false)
{
    internal LevelDuration End(TimeSpan span, bool partial, bool resumed) =>
        new(span, partial, !partial && (Minimum is null || span < Minimum) ? span : Minimum, Resumed: partial && resumed);
}

public sealed record SignalObservation
{
    public bool? High { get; init; }
    public bool Partial { get; init; } = true;
    public TimeSpan Elapsed { get; init; }
    public DateTime? SampledAt { get; init; }
    public TimeSpan? Interval { get; init; }
    public TimeSpan? Longest { get; init; }
    public LevelDuration On { get; init; } = new();
    public LevelDuration Off { get; init; } = new();
    public long Rises { get; init; }
    public long Gaps { get; init; }
}

public sealed class McDiagnostics(TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private volatile SignalObservation current = new();
    private long started, last;
    public SignalObservation Current => current;

    private readonly object sync = new();

    public void Sample(bool high) { lock (sync) Record(high); }
    public void Interrupt() { lock (sync) MarkGap(); }

    private void Record(bool high)
    {
        long now = time.GetTimestamp();
        var s = current;
        TimeSpan? interval = null;
        if (s.High is not { } wasHigh)
            started = now;
        else
        {
            interval = time.GetElapsedTime(last, now);
            if (wasHigh != high)
            {
                var width = time.GetElapsedTime(started, now);
                s = wasHigh
                    ? s with { On = s.On.End(width, s.Partial, s.Gaps > 0), Partial = false }
                    : s with { Off = s.Off.End(width, s.Partial, s.Gaps > 0), Partial = false, Rises = s.Rises + 1 };
                started = now;
            }
        }
        last = now;
        current = s with {
                High = high, SampledAt = time.GetLocalNow().DateTime, Elapsed = time.GetElapsedTime(started, now),
                Interval = interval, Longest = s.Longest is null || interval > s.Longest ? interval : s.Longest
            };
    }

    private void MarkGap()
    {
        var s = current;
        if (s.High is not { } high) return;
        // 단절을 발견하기까지의 대기 시간은 빼고 마지막 정상 응답까지의 구간만 보존한다.
        s = high
            ? s with { On = new(s.Elapsed, true, s.On.Minimum, Interrupted: true) }
            : s with { Off = new(s.Elapsed, true, s.Off.Minimum, Interrupted: true) };
        current = s with { High = null, Partial = true, Elapsed = default, Interval = null, Gaps = s.Gaps + 1 };
    }

}
