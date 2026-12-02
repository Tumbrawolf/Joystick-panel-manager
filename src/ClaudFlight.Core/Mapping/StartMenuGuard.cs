using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.Mapping;

/// <summary>Stands between the mapping engine and the keyboard so ClaudFlight never presses
/// Ctrl+Escape (or Ctrl+Shift+Escape): those open the Start menu and Task Manager, which, like the
/// Windows key (not in ClaudFlight's key list at all), would let a key sequence from a shared
/// profile launch programs. It doesn't matter whether the Ctrl comes from the same mapping or
/// another one holding it down - Escape is simply not pressed while ClaudFlight holds Ctrl.</summary>
internal sealed class StartMenuGuard(IKeyOutput inner) : IKeyOutput
{
    private const int Escape = 0x1B;
    private const int LeftCtrl = 0xA2;
    private const int RightCtrl = 0xA3;

    private readonly HashSet<int> _down = [];

    public void KeyDown(int virtualKeyCode)
    {
        if (virtualKeyCode == Escape && (_down.Contains(LeftCtrl) || _down.Contains(RightCtrl))) return;
        _down.Add(virtualKeyCode);
        inner.KeyDown(virtualKeyCode);
    }

    public void KeyUp(int virtualKeyCode)
    {
        if (!_down.Remove(virtualKeyCode)) return; // never pressed (refused above), or already let go
        inner.KeyUp(virtualKeyCode);
    }

    /// <summary>True if a step presses Escape together with Ctrl.</summary>
    public static bool OpensStartMenu(KeyStep step) =>
        step.Keys.Contains(Escape) && (step.Keys.Contains(LeftCtrl) || step.Keys.Contains(RightCtrl));
}
