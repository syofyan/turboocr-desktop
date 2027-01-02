namespace TurboOcr.TestSupport;

/// <summary>
/// TimeProvider manual untuk test deterministik: waktu hanya maju lewat <see cref="Advance"/>
/// dan timer (mis. PeriodicTimer) berbunyi saat waktu dimajukan.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    readonly object _gate = new();
    readonly List<ManualTimer> _timers = new();
    DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset? start = null)
    {
        _now = start ?? new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return _now;
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (_gate) return _now.UtcTicks;
    }

    public void Advance(TimeSpan delta)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delta, TimeSpan.Zero);

        List<(TimerCallback Callback, object? State)> due = new();
        lock (_gate)
        {
            _now = _now.Add(delta);
            foreach (var timer in _timers.ToArray())
            {
                if (!timer.IsDue(_now)) continue;
                due.Add((timer.Callback, timer.State));
                timer.RescheduleAfterFire(_now);
            }
        }

        foreach (var (callback, state) in due)
            callback(state);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ManualTimer(this, callback, state, dueTime, period);
        lock (_gate)
        {
            if (timer.IsScheduled) _timers.Add(timer);
        }
        return timer;
    }

    void Remove(ManualTimer timer)
    {
        lock (_gate) _timers.Remove(timer);
    }

    sealed class ManualTimer : ITimer
    {
        readonly ManualTimeProvider _provider;
        readonly object _state;
        DateTimeOffset? _nextDue;
        TimeSpan _period;
        bool _disposed;

        public TimerCallback Callback { get; }
        public object? State => _state;

        public ManualTimer(ManualTimeProvider provider, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _provider = provider;
            Callback = callback;
            _state = state!;
            _period = period;
            lock (provider._gate)
                SetSchedule(provider._now, dueTime, period);
        }

        public bool IsScheduled => !_disposed && _nextDue.HasValue;

        public bool IsDue(DateTimeOffset now) => _nextDue.HasValue && _nextDue.Value <= now;

        void SetSchedule(DateTimeOffset now, TimeSpan dueTime, TimeSpan period)
        {
            _period = period;
            _nextDue = dueTime == Timeout.InfiniteTimeSpan ? null : now + dueTime;
        }

        public void RescheduleAfterFire(DateTimeOffset now)
        {
            if (_disposed || _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero)
                _nextDue = null;
            else
                _nextDue = now + _period;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_provider._gate)
            {
                if (_disposed) return false;
                SetSchedule(_provider._now, dueTime, period);
                if (_nextDue.HasValue && !_provider._timers.Contains(this))
                    _provider._timers.Add(this);
                else if (!_nextDue.HasValue)
                    _provider._timers.Remove(this);
                return true;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _nextDue = null;
            _provider.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
