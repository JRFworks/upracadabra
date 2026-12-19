namespace Upracadabra.Tests;

internal sealed class ManualClock : TimeProvider
{
    private readonly object gate = new();
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    private readonly HashSet<ManualTimer> timers = [];
    public override DateTimeOffset GetUtcNow() { lock (gate) return now; }
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    { var timer = new ManualTimer(this, callback, state); timer.Change(dueTime, period); return timer; }
    public void Advance(TimeSpan amount)
    {
        List<ManualTimer> due;
        lock (gate)
        {
            now += amount; due = timers.Where(x => x.Due is { } time && time <= now).ToList();
            foreach (var timer in due) timer.Due = timer.Period > TimeSpan.Zero ? now + timer.Period : null;
        }
        foreach (var timer in due) timer.Fire();
    }
    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due; public TimeSpan Period; private bool disposed;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock.gate) { if (disposed) return false; Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now + dueTime; Period = period; clock.timers.Add(this); return true; }
        }
        public void Fire() { lock (clock.gate) if (disposed) return; callback(state); }
        public void Dispose() { lock (clock.gate) { disposed = true; clock.timers.Remove(this); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
