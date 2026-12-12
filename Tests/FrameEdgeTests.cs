using Blasphemous.CoopLocal;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class FrameEdgeTests
{
    [Fact]
    public void FirstHeldFrameIsAPress_ThenNot()
    {
        var e = new FrameEdge();
        Assert.False(e.Update(1, false));
        Assert.True(e.Update(2, true));
        Assert.False(e.Update(3, true));
        Assert.False(e.Update(4, true));
    }

    [Fact]
    public void ReleaseThenPressFiresAgain()
    {
        var e = new FrameEdge();
        e.Update(1, true);
        e.Update(2, false);
        Assert.True(e.Update(3, true));
    }

    [Fact]
    public void SameFrameConsumersSeeSameValue_AndReadIsNotReEvaluated()
    {
        var e = new FrameEdge();
        int reads = 0;
        System.Func<bool> read = () => { reads++; return true; };
        Assert.True(e.Evaluate(5, read));
        Assert.True(e.Evaluate(5, read));   // misma respuesta, sin releer
        Assert.Equal(1, reads);
        Assert.False(e.Evaluate(6, read));  // sigue pulsado: ya no es flanco
        Assert.Equal(2, reads);
    }

    [Fact]
    public void PumpedEveryFrame_EnteringRangeWhileHoldingIsNotAPress()
    {
        var e = new FrameEdge();
        e.Update(1, true);   // el bombeo lo evalua cada fotograma aunque nadie pregunte
        e.Update(2, true);
        Assert.False(e.Evaluate(3, () => true));
    }

    [Fact]
    public void InputSendGate_ThrottlesSteadyStateTo60Hz_AndSendsEdgesImmediately()
    {
        var gate = new InputSendGate();

        // First call always sends
        Assert.True(gate.ShouldSend(0.000f, 0));

        // 144 Hz steady-state frames (~6.94 ms apart) without button changes should throttle to ~60 Hz
        int steadySent = 0;
        for (int i = 1; i <= 144; i++)
        {
            if (gate.ShouldSend(i / 144f, 0)) steadySent++;
        }
        Assert.InRange(steadySent, 58, 62);

        // Button change mid-interval sends immediately even right after a steady send
        Assert.True(gate.ShouldSend(1.001f, 0x0010));
        // Same button held 2 ms later is throttled
        Assert.False(gate.ShouldSend(1.003f, 0x0010));
        // Button release 4 ms later sends immediately
        Assert.True(gate.ShouldSend(1.005f, 0));

        // Reset restores initial send behavior
        gate.Reset();
        Assert.True(gate.ShouldSend(1.006f, 0));
    }
}
