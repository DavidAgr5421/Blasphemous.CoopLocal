namespace Blasphemous.CoopLocal;

// Flanco de subida de un boton evaluado como mucho una vez por fotograma. Logica pura (sin Unity) para poder probarla.
// Varios consumidores en el mismo fotograma ven el mismo valor; la primera evaluacion de cada fotograma fija el resultado.
internal sealed class FrameEdge
{
    private int lastFrame = -1;
    private bool previousHeld;
    private bool down;

    internal bool IsStale(int frame) => lastFrame != frame;

    internal bool Update(int frame, bool held)
    {
        lastFrame = frame;
        down = held && !previousHeld;
        previousHeld = held;
        return down;
    }

    internal bool Down => down;

    internal bool Evaluate(int frame, System.Func<bool> readHeld)
    {
        return IsStale(frame) ? Update(frame, readHeld()) : down;
    }
}

/// <summary>
/// Caps steady-state client input packets to ~60 Hz while allowing immediate sends whenever any button bit changes.
/// Pure (Unity-free) so it can be unit tested.
/// </summary>
public sealed class InputSendGate
{
    public const float DefaultInterval = 1f / 60f;

    private readonly float _interval;
    private float _nextSend;
    private bool _hasSent;
    private ushort _lastButtons;

    public InputSendGate(float interval = DefaultInterval)
    {
        _interval = interval > 0f ? interval : DefaultInterval;
    }

    public bool ShouldSend(float now, ushort buttons)
    {
        if (!_hasSent || buttons != _lastButtons)
        {
            _hasSent = true;
            _lastButtons = buttons;
            _nextSend = now + _interval;
            return true;
        }
        if (now < _nextSend) return false;
        _nextSend += _interval;
        if (now - _nextSend > _interval) _nextSend = now + _interval;
        return true;
    }

    public void Reset()
    {
        _hasSent = false;
        _nextSend = 0f;
        _lastButtons = 0;
    }
}
