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

    /// <summary>LabVIEW's Visible Items a control shows or hides other than usual (2026-12-29, issue #325).</summary>
    internal const string ShowAttribute = "show", HideAttribute = "hide";

    /// <summary>panel_objects.VISIBLE_ITEMS - ShownNamesTests holds the two together.</summary>
    internal static readonly string[] VisibleItems =
        ["Digital Display", "Display Style", "Graph Palette", "Horizontal Scrollbar", "Index Display", "Plot Legend", "Radix",
         "Scale", "Vertical Scrollbar", "X Scale", "X Scrollbar", "Y Scale"];

    /// <summary>A number's data entry limits <c>min,max[,increment]</c>, and the scale of a slide or knob
    /// <c>min,max[,major,minor][,log]</c> (2026-12-29, issue #325).</summary>
    internal const string LimitsAttribute = "limits", ScaleAttribute = "scale";

    /// <summary>What is wrong with a <c>limits=</c> on this type, or null.</summary>
    internal static string? LimitsProblem(string text, string type)
    {
        if (!Regex.IsMatch(type, @"^(u?int(8|16|32|64)|single|double)(\{|$)")) return "it is for an integer, single or double";
        var given = text.Split(',');
        return given.Length is 2 or 3 && given.All(x => x.Trim().Length == 0 || Number(x, out _))
            ? null : "write least,greatest or least,greatest,increment; an empty place is the type's own";
    }

    /// <summary>What is wrong with a <c>scale=</c>, or null; <paramref name="look"/> is the resolved look.</summary>
    internal static string? ScaleProblem(string text, string? look)
    {
        // with no look= it may be a slide all the same: an fpclass trailer, a ctl=, a palette=
        if (look is not null && ControlLooks.Names[look].Class is not ("stdSlide" or "stdKnob"))
            return "it is for a number with the look= of a slide, tank, progress bar, knob or meter";
        var given = text.Split(',').ToList();
        var log = given[^1].Trim().Equals("log", StringComparison.OrdinalIgnoreCase);
        if (log) given.RemoveAt(given.Count - 1);
        var v = given.Select(x => Number(x, out var d) ? d : double.NaN).ToArray();
        return v.Length is 2 or 4 && v.All(double.IsFinite) && v[0] != v[1] && v.Skip(2).All(x => x > 0) && !(log && Math.Min(v[0], v[1]) <= 0)
            ? null : "write least,greatest or least,greatest,marks,small marks, `log` behind them for a logarithmic scale above 0";
    }

    private static bool Number(string text, out double value) =>
        double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);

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
