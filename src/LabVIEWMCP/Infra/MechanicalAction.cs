namespace LabVIEWMcp.Infra;

/// <summary>
/// A Boolean control's MECHANICAL ACTION as AIXML `style=` names it. The composer writes it into
/// bits 16-18 of the boolean's ddo objFlags, and the reader names it back
/// (aixml2vi.MECHANICAL_ACTIONS, vi2aixml.mechanical_action). Measured 2026-11-29: each style
/// composed and LabVIEW's VI Server `Mechanical Action` read back 0..5 in the dialog's order.
/// `latched` is NI's own spelling, the same 0x20000 as latchWhenPressed. Every latch variant
/// carries 0x20000 and resets itself once read; no switch variant does.
/// docs/aixml-reference.md, "Mechanical action".
/// </summary>
internal static class MechanicalAction
{
    /// <summary>Style -> the objFlags bits the composer writes.</summary>
    internal static readonly IReadOnlyDictionary<string, int> Styles = new Dictionary<string, int>
    {
        ["switchWhenPressed"] = 0x00000,
        ["switchWhenReleased"] = 0x40000,
        ["switchUntilReleased"] = 0x10000,
        ["latchWhenPressed"] = 0x20000,
        ["latched"] = 0x20000,
        ["latchWhenReleased"] = 0x60000,
        ["latchUntilReleased"] = 0x30000,
    };

    /// <summary>True when the style names a mechanical action at all.</summary>
    internal static bool IsAction(string? style) => style is not null && Styles.ContainsKey(style);

    /// <summary>True for a LATCH variant - one that resets itself after it is read.</summary>
    internal static bool IsLatch(string? style) =>
        style is not null && Styles.TryGetValue(style, out var bits) && (bits & 0x20000) != 0;
}
