using ClaudFlight.Core.Keyboard;
using ClaudFlight.Core.Models;

namespace ClaudFlight.Core.Mapping;

/// <summary>Plain descriptions of what a profile's keyboard mappings press, for showing someone
/// before they keep mappings from a file they were sent.</summary>
public static class KeyMappingSummary
{
    /// <summary>One line per key mapping, e.g. "presses G" or "types Ctrl+L, wait 200, Enter".</summary>
    public static IReadOnlyList<string> Describe(IEnumerable<KeyBinding> keyBindings) =>
        keyBindings.Select(k => k.Sequence is { Count: > 0 } steps
            ? $"types {KeySequenceText.Format(steps)}"
            : $"presses {KeySequenceText.Name(k.VirtualKeyCode)}").ToList();
}
