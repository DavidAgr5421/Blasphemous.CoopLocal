using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class SnapshotInterpolatorTests
{
    [Fact]
    public void Midpoint_BetweenTwoSnapshots_IsLinear()
    {
        var interp = new SnapshotInterpolator();
        interp.Add(0.0, 0f, 0f);
        interp.Add(1.0, 3f, -2f); // 3.6 units away: below the teleport distance, so the track is kept

        Assert.True(interp.Sample(0.5, out float x, out float y));
        Assert.Equal(1.5f, x, 3);
        Assert.Equal(-1f, y, 3);
    }

    [Fact]
    public void Extrapolation_IsCappedAt015Seconds_ThenHolds()
    {
        var interp = new SnapshotInterpolator();
        interp.Add(0.0, 0f, 0f, 10f, 0f);

        interp.Sample(0.1, out float x, out _);
        Assert.Equal(1f, x, 3);

        interp.Sample(1.0, out x, out _);
        Assert.Equal(1.5f, x, 3); // 10 u/s * 0.15 s, then held
    }

    [Fact]
    public void Sample_BeforeOldest_ReturnsOldest_AndEmptyReturnsFalse()
    {
        var interp = new SnapshotInterpolator();
        Assert.False(interp.Sample(0.0, out _, out _));

        interp.Add(1.0, 3f, 4f);
        Assert.True(interp.Sample(0.0, out float x, out float y));
        Assert.Equal(3f, x, 3);
        Assert.Equal(4f, y, 3);
    }

    [Fact]
    public void Teleport_ClearsBuffer_AndRestartsFromNewPosition()
    {
        var interp = new SnapshotInterpolator();
        interp.Add(0.0, 0f, 0f);
        interp.Add(0.1, 1f, 0f);
        interp.Add(0.2, 2f, 0f);

        interp.Add(0.3, 100f, 0f); // more than 5 units from the newest snapshot

        Assert.Equal(1, interp.Count);
        Assert.True(interp.Sample(0.1, out float x, out _));
        Assert.Equal(100f, x, 3);
    }

    [Fact]
    public void OutOfOrderInsertion_KeepsTimeOrder()
    {
        var interp = new SnapshotInterpolator();
        interp.Add(0.2, 2f, 0f);
        interp.Add(0.0, 0f, 0f);
        interp.Add(0.1, 1f, 0f);

        interp.Sample(0.05, out float before, out _);
        interp.Sample(0.15, out float after, out _);
        Assert.Equal(0.5f, before, 3);
        Assert.Equal(1.5f, after, 3);
    }

    [Fact]
    public void FullBuffer_DropsOldestSnapshot()
    {
        var interp = new SnapshotInterpolator();
        for (int i = 0; i < SnapshotInterpolator.MaxSnapshots + 3; i++)
        {
            interp.Add(i * 0.1, i * 0.5f, 0f);
        }

        Assert.Equal(SnapshotInterpolator.MaxSnapshots, interp.Count);
        interp.Sample(0.0, out float oldest, out _); // the first three were dropped: oldest is i = 3
        Assert.Equal(1.5f, oldest, 3);
    }

    [Fact]
    public void Velocity_IsDerivedFromLastTwoSnapshots()
    {
        var interp = new SnapshotInterpolator();
        interp.Add(0.0, 0f, 0f);
        interp.Add(0.1, 1f, 2f); // velocity (10, 20) u/s

        // Extrapolate 0.1 s past the newest snapshot: (1 + 10 * 0.1, 2 + 20 * 0.1)
        interp.Sample(0.2, out float x, out float y);
        Assert.Equal(2f, x, 3);
        Assert.Equal(4f, y, 3);
    }

    [Fact]
    public void Velocity_NotDerivedAfterTeleport()
    {
        var interp = new SnapshotInterpolator();
        interp.Add(0.0, 0f, 0f);
        interp.Add(0.1, 50f, 0f); // teleport: buffer restarts with zero velocity

        interp.Sample(0.2, out float x, out _);
        Assert.Equal(50f, x, 3);
    }

    [Fact]
    public void AdaptiveInterpDelay_SettlesLowOnSteadyLan_AndRisesOnJitter()
    {
        var adaptive = new AdaptiveInterpDelay(0.055f, 0.18f, 0.10f, 1f / 30f);
        Assert.Equal(0.10f, adaptive.CurrentDelay, 3);

        // Steady 30 Hz LAN arrivals -> settles toward minDelay
        double t = 0.0;
        for (int i = 0; i < 120; i++)
        {
            t += 1.0 / 30.0;
            adaptive.Observe(t);
        }
        Assert.InRange(adaptive.CurrentDelay, 0.055f, 0.065f);

        float settledLan = adaptive.CurrentDelay;

        // Heavy jittery arrivals (alternating 10ms / 90ms) -> rises quickly
        for (int i = 0; i < 20; i++)
        {
            t += (i % 2 == 0) ? 0.010 : 0.090;
            adaptive.Observe(t);
        }
        Assert.True(adaptive.CurrentDelay > settledLan + 0.03f);
        Assert.True(adaptive.CurrentDelay <= 0.18f);

        // Large stream pause (> 0.5s) does not corrupt delay
        float beforeGap = adaptive.CurrentDelay;
        t += 2.0;
        adaptive.Observe(t);
        Assert.Equal(beforeGap, adaptive.CurrentDelay, 4);

        adaptive.Reset();
        Assert.Equal(0.10f, adaptive.CurrentDelay, 3);
    }
}
