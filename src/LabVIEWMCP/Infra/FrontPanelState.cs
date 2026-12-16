using System.Text.RegularExpressions;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A front-panel control's VISIBLE and DISABLED state, authored as <c>visible="false"</c> and
/// <c>disabled="true"</c> | <c>disabled="grayed"</c> on a <c>Control</c> or <c>Indicator</c> - our
/// extension, which the pylabview composer writes (aixml2vi.FP_DISABLED) and the reader writes
/// back. NI's AIXML has neither and its schema is CLOSED (an undeclared attribute is Error -2628
/// for the whole document), so on backend grpc both are stripped before the document reaches NI's
/// service and the answer says so (<c>frontPanelStateIgnored</c>).
///
/// Measured on LabVIEW 2026, 2026-12-01 (docs/aixml-reference.md, "Visible and disabled"): the
/// bits sit in the control record's own objFlags - 0x8 not visible, 0x200 Disabled, 0x280 Disabled
/// and Grayed Out; a typedef instance carries 0x8 on its holder and the disable bits on its body.
///
/// The CAPTION goes the same way (measured 2026-12-01, docs/aixml-reference.md "Caption"):
/// <c>caption="text"</c> is a SHOWN caption with the label hidden, <c>captionVisible="false"</c>
/// beside it a hidden caption with its own text - a caption part (partID 82) before the label
/// part in the control record, which aixml2vi.set_caption writes. Both are stripped on grpc and
/// the control named in <c>frontPanelStateIgnored</c> like a visible/disabled state.
///
/// So does a numeric's DISPLAY FORMAT (measured 2026-12-01, docs/aixml-reference.md "Display
/// format"): <c>format="%.2f"</c> is the format string of the number label (numLabel, partID 10),
/// which aixml2vi.set_format writes - VI Server's Numeric Text.Format String, from which LabVIEW
/// derives Format and Precision. Only on a plain numeric of <see cref="FormatTypes"/>.
///
/// A control's palette LOOK, <c>look=</c> (<see cref="ControlLooks"/>, 2026-12-08), is stripped the same way.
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

    /// <summary>The display format's TEXT attribute: a numeric format string such as %.2f.</summary>
    internal const string FormatAttribute = "format";

    /// <summary>
    /// A diagram CONSTANT's label kept shown through the composer's tidy (aixml2vi.label_shown,
    /// 2026-12-15): "true" or "false" (the default, hidden). Stripped on grpc like the rest.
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

    private static readonly Regex Tag = new(@"<(Control|Indicator)\b[^>]*?/?>", RegexOptions.Compiled);
    private static readonly Regex StateAttr = new(@"\s(visible|disabled|caption|captionVisible|format|look)\s*=\s*""([^""]*)""", RegexOptions.Compiled);
    private static readonly Regex ConstantTag = new(@"<Constant\b[^>]*?/?>", RegexOptions.Compiled);
    private static readonly Regex ConstantAttr = new(@"\s(labelVisible)\s*=\s*""([^""]*)""", RegexOptions.Compiled);
    private static readonly Regex NameAttr = new(@"\s_name\s*=\s*""([^""]*)""", RegexOptions.Compiled);

    /// <summary>
    /// The document with every <c>visible</c>/<c>disabled</c>/<c>caption</c>/<c>captionVisible</c>/<c>format</c> attribute of a Control or Indicator
    /// removed, and the labels that asked for a state other than the default - those are what NI's
    /// converter would not write. Nothing else in the text changes.
    /// </summary>
    internal static (string Aixml, IReadOnlyList<string> NonDefault, bool Stripped) Strip(string aixml)
    {
        var asked = new List<string>();
        var stripped = false;
        var text = Tag.Replace(aixml, m =>
        {
            var attrs = StateAttr.Matches(m.Value);
            if (attrs.Count == 0) return m.Value;
            stripped = true;
            if (attrs.Any(a => !IsDefault(a.Groups[1].Value, a.Groups[2].Value)))
                asked.Add(NameAttr.Match(m.Value) is { Success: true } n ? n.Groups[1].Value : "(unnamed)");
            return StateAttr.Replace(m.Value, "");
        });
        // a diagram constant's labelVisible (2026-12-15) - NI's schema has no such attribute either
        text = ConstantTag.Replace(text, m =>
        {
            var attrs = ConstantAttr.Matches(m.Value);
            if (attrs.Count == 0) return m.Value;
            stripped = true;
            if (attrs.Any(a => !IsDefault(a.Groups[1].Value, a.Groups[2].Value)))
                asked.Add(NameAttr.Match(m.Value) is { Success: true } n ? n.Groups[1].Value : "(unnamed)");
            return ConstantAttr.Replace(m.Value, "");
        });
        return (text, asked, stripped);
    }

    private static bool IsDefault(string attribute, string value) => attribute switch
    {
        "visible" or "captionVisible" => value == "true",
        "labelVisible" => value == "false",
        "caption" or "format" or "look" => false,   // always something NI's converter cannot write
        _ => value == "false",
    };
}
