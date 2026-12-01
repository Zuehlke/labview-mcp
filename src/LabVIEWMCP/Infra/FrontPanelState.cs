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

    private static readonly Regex Tag = new(@"<(Control|Indicator)\b[^>]*?/?>", RegexOptions.Compiled);
    private static readonly Regex StateAttr = new(@"\s(visible|disabled|caption|captionVisible)\s*=\s*""([^""]*)""", RegexOptions.Compiled);
    private static readonly Regex NameAttr = new(@"\s_name\s*=\s*""([^""]*)""", RegexOptions.Compiled);

    /// <summary>
    /// The document with every <c>visible</c>/<c>disabled</c>/<c>caption</c>/<c>captionVisible</c> attribute of a Control or Indicator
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
        return (text, asked, stripped);
    }

    private static bool IsDefault(string attribute, string value) => attribute switch
    {
        "visible" or "captionVisible" => value == "true",
        "caption" => false,         // a caption always asks for something NI's converter cannot write
        _ => value == "false",
    };
}
