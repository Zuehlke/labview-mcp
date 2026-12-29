using System.Text.RegularExpressions;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A front-panel control's VISIBLE and DISABLED state, authored as <c>visible="false"</c> and
/// <c>disabled="true"</c> | <c>disabled="grayed"</c> on a <c>Control</c> or <c>Indicator</c> - our
/// extension, which the pylabview composer writes (aixml2vi.FP_DISABLED) and the reader writes
/// back. NI's AIXML has neither (its converter, removed 2026-12-21, refused them).
///
/// Measured on LabVIEW 2026, 2026-12-01 (docs/aixml-reference.md, "Visible and disabled"): the
/// bits sit in the control record's own objFlags - 0x8 not visible, 0x200 Disabled, 0x280 Disabled
/// and Grayed Out; a typedef instance carries 0x8 on its holder and the disable bits on its body.
///
/// The CAPTION goes the same way (measured 2026-12-01, docs/aixml-reference.md "Caption"):
/// <c>caption="text"</c> is a SHOWN caption with the label hidden, <c>captionVisible="false"</c>
/// beside it a hidden caption with its own text - a caption part (partID 82) before the label
/// part in the control record, which aixml2vi.set_caption writes.
///
/// So does a numeric's DISPLAY FORMAT (measured 2026-12-01, docs/aixml-reference.md "Display
/// format"): <c>format="%.2f"</c> is the format string of the number label (numLabel, partID 10),
/// which aixml2vi.set_format writes - VI Server's Numeric Text.Format String, from which LabVIEW
/// derives Format and Precision. Only on a plain numeric of <see cref="FormatTypes"/>.
///
/// A control's palette LOOK, <c>look=</c> (<see cref="ControlLooks"/>, 2026-12-08), is our extension too.
/// </summary>
internal static class FrontPanelState
{
    /// <summary>The values the composer knows; absent is the default (visible, enabled).</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Values = new Dictionary<string, string[]>
    {
        ["visible"] = ["true", "false"],
        ["disabled"] = ["false", "true", "grayed"],
        ["captionVisible"] = ["true", "false"],
    };

    /// <summary>The caption's TEXT attribute; any non-empty text (an empty one is refused).</summary>
    internal const string CaptionAttribute = "caption";

    /// <summary>The tip strip's TEXT attribute (lvheap.set_help, 2026-12-24): any text; empty is none.</summary>
    internal const string TipStripAttribute = "tipStrip";

    /// <summary>The text on a Boolean (2026-12-28, issue #325).</summary>
    internal const string ButtonTextAttribute = "buttonText";

    /// <summary>The name a call, function or structure SHOWS on the diagram (2026-12-28, issue #325).</summary>
    internal const string NodeLabelAttribute = "nodeLabel";

    /// <summary>The display format's TEXT attribute: a numeric format string such as %.2f.</summary>
    internal const string FormatAttribute = "format";

    /// <summary>
    /// A diagram CONSTANT's label kept shown through the composer's tidy (aixml2vi.label_shown,
    /// 2026-12-15): "true" or "false" (the default, hidden). On a Control or Indicator "true" is the
    /// default, and "false" hides the label (2026-12-25).
    /// </summary>
    internal const string LabelVisibleAttribute = "labelVisible";

    /// <summary>
    /// The AIXML types a display format is written on - kept equal to aixml2vi.FORMAT_INT_TYPES /
    /// FORMAT_FLOAT_TYPES and aixml_lint.FORMAT_TYPES. A floating-point type may carry a unit
    /// (<c>double{m}</c>); an integer with braces is an ENUM, refused.
    /// </summary>
    internal static readonly string[] FormatTypes =
        ["int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "single", "double", "extended"];

    /// <summary>A conversion LabVIEW's numeric format takes; searched, not matched whole (aixml2vi.FORMAT_CONVERSION).</summary>
    private static readonly Regex FormatConversion = new(@"%(?:<|[-+#0 ^_]*\d*(?:[._]\d+)?[fegdxobup])",
                                                         RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Why a (unescaped) format string is refused; null when the composer takes it.</summary>
    internal static string? FormatProblem(string format) =>
        format.Length == 0
            ? "format=\"\" - a display format needs a conversion such as %.2f; omit format= for the default"
            : !FormatConversion.IsMatch(format)
                ? $"format=\"{format}\" has no numeric conversion - it needs % plus one of f e g d x o b u p " +
                  "(%.2f, %#.3g, %x, %.2p ...) or a time format %<...>"
                : null;

    /// <summary>True when an AIXML type literal takes format= (<see cref="FormatTypes"/>).</summary>
    internal static bool TakesFormat(string? type)
    {
        var t = (type ?? "").Trim();
        var brace = t.IndexOf('{');
        var bare = brace < 0 ? t : t[..brace];
        if (!FormatTypes.Contains(bare, StringComparer.Ordinal)) return false;
        return brace < 0 || bare is "single" or "double" or "extended";
    }
}
