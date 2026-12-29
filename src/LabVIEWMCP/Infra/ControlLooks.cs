using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A Boolean's or ring's LOOK, <c>look="Stop Button"</c> on a <c>Control</c> or <c>Indicator</c>
/// (issue #186, 2026-12-08): which palette object of its class it is. LabVIEW keeps every Boolean
/// as one object class (stdBool) and every ring as another (stdRing); the look is the class's annex
/// <c>rsrcID</c>, the palette object's STYLE ID - the value LabVIEW's own <c>New VI Object</c> style
/// ring gives each name. The pylabview reader writes it, the composer builds it from a part cut off a
/// real panel object (aixml2vi.CONTROL_LOOKS, the authority; <see cref="Names"/> is kept equal to it
/// by a test). Until that day a Menu Ring came back a Text Ring and a Stop Button a Push Button, in
/// silence. NI's AIXML has no look, and its schema is CLOSED, so on grpc it is stripped with the
/// front-panel state (<see cref="FrontPanelState"/>).
/// </summary>
internal static class ControlLooks
{
    internal const string Attribute = "look";

    /// <summary>The composer's looks, by LabVIEW's style name: (class, style id). aixml2vi.CONTROL_LOOKS.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Class, int StyleId)> Names =
        new Dictionary<string, (string, int)>(StringComparer.Ordinal)
        {
            ["Push Button"] = ("stdBool", 21001),
            ["Rocker"] = ("stdBool", 21002),
            ["Vert Rocker"] = ("stdBool", 21740),
            ["Round LED (modern)"] = ("stdBool", 21012),
            ["Square LED (modern)"] = ("stdBool", 21013),
            ["Horizontal Toggle Switch (modern)"] = ("stdBool", 21700),
            ["Vertical Toggle Switch (modern)"] = ("stdBool", 21005),
            ["Slide Switch"] = ("stdBool", 21011),
            ["Vertical Slide Switch (modern)"] = ("stdBool", 21741),
            ["OK Button (modern)"] = ("stdBool", 21738),
            ["Cancel Button (modern)"] = ("stdBool", 21739),
            ["Stop Button"] = ("stdBool", 21230),
            ["Text Ring (modern)"] = ("stdRing", 21601),
            ["Menu Ring (modern)"] = ("stdRing", 21600),
        };

    /// <summary>The look a value names - its full name, the name without <c>(modern)</c>, case ignored - or null.</summary>
    internal static string? Resolve(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var k = value.Trim();
        return Names.Keys.FirstOrDefault(n => string.Equals(n, k, StringComparison.OrdinalIgnoreCase)
            || string.Equals(n.Replace(" (modern)", "", StringComparison.Ordinal), k, StringComparison.OrdinalIgnoreCase));
    }

    internal static string Known => string.Join(", ", Names.Keys.Order(StringComparer.Ordinal));

    /// <summary>The reader's note for a look no look= names (vi2aixml._look), a typedef binding no ctl=
    /// names (vi2aixml.set_typedef_ctls), or what the panel shows beside its controls and no trailer
    /// carries (panel_objects.not_carried), as an XML comment.</summary>
    private static readonly Regex NotCarried = new(@"<!--\s*vi2aixml:\s*(?<what>look|typedef|panel) not carried:\s*(?<line>.*?)\s*-->",
                                                   RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>
    /// <c>lookNotCarried</c> for an answer that read a VI: one line per control whose palette look
    /// the export does not carry, so a regeneration would change it - null when there is none.
    /// </summary>
    internal static JsonArray? NotCarriedIn(string aixmlPath, string what = "look")
    {
        string text;
        try { text = File.ReadAllText(aixmlPath); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        var lines = NotCarried.Matches(text).Where(m => m.Groups["what"].Value == what)
            .Select(m => (JsonNode)System.Net.WebUtility.HtmlDecode(m.Groups["line"].Value)).ToArray();
        return lines.Length == 0 ? null : new JsonArray(lines);
    }

    /// <summary>
    /// The fields an answer that read a VI carries for what the export lost: <c>lookNotCarried</c>,
    /// <c>typedefNotCarried</c> for a typedef instance that would come back as a plain copy of its type, and
    /// <c>panelNotCarried</c> for a tab control, picture, splitter ... - nothing where the export carries everything.
    /// </summary>
    internal static IEnumerable<(string Key, JsonNode? Value)> NotCarriedFields(string aixmlPath, bool notes)
    {
        foreach (var (what, note) in new[] { ("look", NotCarriedNote), ("typedef", TypedefNotCarriedNote),
                                            ("panel", PanelNotCarriedNote) })
        {
            if (NotCarriedIn(aixmlPath, what) is not { } lines) continue;
            yield return ($"{what}NotCarried", lines);
            if (notes) yield return ($"{what}Note", JsonValue.Create(note));
        }
    }

    internal const string TypedefNotCarriedNote =
        "These are typedef instances the export does not name with ctl=: a VI composed from it holds a plain " +
        "copy of the type there, which no longer follows the .ctl. Edit such a VI in place (pylv_route), or " +
        "bind them again afterwards: lvai_bind_pane_typedef for the pane, lvai_bind_typedef_constants or " +
        "lvai_swap_subvis constantsJson for constants, each with a label of its own.";

    internal const string PanelNotCarriedNote =
        "The front panel shows these beside its controls, and the export does not carry them: a VI composed " +
        "from it has lost them. Edit such a VI in place (pylv_route), or tell the user what goes.";

    internal const string NotCarriedNote =
        "These controls' palette look is not in the export: composed again they come back as the default " +
        "Boolean (Push Button, Round LED as indicator) or Text Ring. To keep a supplied panel use " +
        "lvai_graft_diagram; look= names the looks the composer builds.";
}
