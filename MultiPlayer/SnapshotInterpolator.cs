using System;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Unity-free snapshot buffer that smooths a remote position. Snapshots are stamped by the receiver (any monotonic clock,
/// e.g. Time.unscaledTime) and the caller samples at a render time that lags behind "now" by an interpolation delay.
/// Between two snapshots the position is interpolated linearly; past the newest snapshot it is extrapolated with the
/// newest velocity for at most <see cref="MaxExtrapolation"/> seconds and then held; before the oldest it is the oldest.
/// </summary>
public sealed class SnapshotInterpolator
{
    /// <summary>Ring capacity; the oldest snapshot is dropped when a newer one arrives on a full buffer.</summary>
    public const int MaxSnapshots = 8;
    /// <summary>Longest time (seconds) a position is extrapolated past the newest snapshot before it holds.</summary>
    public const float MaxExtrapolation = 0.15f;
    /// <summary>A newer snapshot further than this (world units) from the newest one is a teleport: the buffer restarts.</summary>
    public const float TeleportDistance = 5f;

    private struct Snapshot
    {
        public double Time;
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
    }

    private readonly Snapshot[] _snaps = new Snapshot[MaxSnapshots];
    private int _count;

    /// <summary>Number of buffered snapshots.</summary>
    public int Count => _count;

    /// <summary>Forgets every snapshot (the next Add starts a new track).</summary>
    public void Reset()
    {
        _count = 0;
    }

    /// <summary>
    /// Adds a snapshot without velocity: the velocity of the newest snapshot is derived from the last two snapshots
    /// (zero when there is no previous one or the time step is not positive).
    /// </summary>
    public void Add(double time, float x, float y)
    {
        Store(time, x, y, 0f, 0f, derive: true);
    }

    /// <summary>Adds a snapshot that carries its own velocity (units per second).</summary>
    public void Add(double time, float x, float y, float vx, float vy)
    {
        Store(time, x, y, vx, vy, derive: false);
    }

    /// <summary>
    /// True when the buffer holds snapshots but the newest one is more than <paramref name="gap"/> seconds older than
    /// <paramref name="renderTime"/>: the render time has run past the data, so the puppet is really starved.
    /// </summary>
    public bool IsStarved(double renderTime, double gap)
    {
        return _count > 0 && renderTime - _snaps[_count - 1].Time > gap;
    }

    /// <summary>
    /// Position at <paramref name="renderTime"/>. Returns false only when the buffer is empty (x and y are then zero).
    /// </summary>
    public bool Sample(double renderTime, out float x, out float y)
    {
        if (_count == 0)
        {
            x = 0f;
            y = 0f;
            return false;
        }

        Snapshot oldest = _snaps[0];
        if (renderTime <= oldest.Time)
        {
            x = oldest.X;
            y = oldest.Y;
            return true;
        }

        Snapshot newest = _snaps[_count - 1];
        if (renderTime >= newest.Time)
        {
            float ahead = (float)Math.Min(renderTime - newest.Time, MaxExtrapolation);
            x = newest.X + newest.Vx * ahead;
            y = newest.Y + newest.Vy * ahead;
            return true;
        }

        // renderTime lies strictly inside the buffered range: find the first snapshot at or after it.
        int next = 1;
        while (_snaps[next].Time < renderTime) next++;
        Snapshot a = _snaps[next - 1];
        Snapshot b = _snaps[next];
        double span = b.Time - a.Time;
        float t = span > 0.0 ? (float)((renderTime - a.Time) / span) : 1f;
        x = a.X + (b.X - a.X) * t;
        y = a.Y + (b.Y - a.Y) * t;
        return true;
    }

    private void Store(double time, float x, float y, float vx, float vy, bool derive)
    {
        if (_count > 0)
        {
            Snapshot newest = _snaps[_count - 1];
            if (time >= newest.Time && DistanceSquared(newest.X, newest.Y, x, y) > TeleportDistance * TeleportDistance)
            {
                _count = 0; // teleport or scene change: restart the track from this snapshot
            }
        }

        // Keep the buffer ordered by time, so late arrivals are inserted where they belong.
        int index = _count;
        while (index > 0 && _snaps[index - 1].Time > time) index--;

        if (_count == MaxSnapshots)
        {
            if (index == 0) return; // older than everything buffered: nothing useful to keep
            Array.Copy(_snaps, 1, _snaps, 0, _count - 1);
            _count--;
            index--;
        }

        Array.Copy(_snaps, index, _snaps, index + 1, _count - index);
        _snaps[index] = new Snapshot { Time = time, X = x, Y = y, Vx = vx, Vy = vy };
        _count++;

        if (derive && index == _count - 1 && _count >= 2)
        {
            Snapshot previous = _snaps[_count - 2];
            double dt = time - previous.Time;
            if (dt > 0.0)
            {
                _snaps[index].Vx = (float)((x - previous.X) / dt);
                _snaps[index].Vy = (float)((y - previous.Y) / dt);
            }
        }
    }

    private static float DistanceSquared(float x0, float y0, float x1, float y1)
    {
        float dx = x1 - x0;
        float dy = y1 - y0;
        return dx * dx + dy * dy;
    }
}

/// <summary>
/// Pure (Unity-free) adaptive interpolation delay driven by packet inter-arrival interval and jitter.
/// Rises quickly when jitter increases (preventing underruns) and settles slowly back toward <c>minDelay</c> on steady LAN.
/// </summary>
public sealed class AdaptiveInterpDelay
{
    private readonly float _minDelay;
    private readonly float _maxDelay;
    private readonly float _initialDelay;
    private readonly float _expectedInterval;

    private float _currentDelay;
    private float _avgInterval;
    private float _jitter;
    private double _lastTime;
    private bool _hasLast;

    public AdaptiveInterpDelay(float minDelay, float maxDelay, float initialDelay, float expectedInterval)
    {
        _minDelay = minDelay;
        _maxDelay = maxDelay < minDelay ? minDelay : maxDelay;
        _initialDelay = Clamp(initialDelay, _minDelay, _maxDelay);
        _expectedInterval = expectedInterval > 0f ? expectedInterval : 1f / 30f;
        Reset();
    }

    public float CurrentDelay => _currentDelay;
    public float CurrentDelayMs => _currentDelay * 1000f;

    public void Observe(double now)
    {
        if (!_hasLast)
        {
            _hasLast = true;
            _lastTime = now;
            return;
        }

        double dt = now - _lastTime;
        _lastTime = now;
        if (dt <= 0.0 || dt > 0.5) return;

        float fdt = (float)dt;
        _avgInterval += 0.1f * (fdt - _avgInterval);
        float diff = Math.Abs(fdt - _avgInterval);
        _jitter += 0.15f * (diff - _jitter);

        float target = Clamp(_avgInterval + 2.5f * _jitter, _minDelay, _maxDelay);
        float slew = target > _currentDelay ? 0.25f : 0.04f;
        _currentDelay = Clamp(_currentDelay + slew * (target - _currentDelay), _minDelay, _maxDelay);
    }

    public void Reset()
    {
        _currentDelay = _initialDelay;
        _avgInterval = _expectedInterval;
        _jitter = 0f;
        _lastTime = 0.0;
        _hasLast = false;
    }

    private static float Clamp(float v, float min, float max)
    {
        if (v < min) return min;
        if (v > max) return max;
        return v;
    }
}
