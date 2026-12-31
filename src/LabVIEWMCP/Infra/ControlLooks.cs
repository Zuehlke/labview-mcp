using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A Boolean's, ring's or number's (slide, knob, tank ...; 2026-12-29) LOOK, <c>look="Stop Button"</c> on a <c>Control</c> or <c>Indicator</c>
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
            // the Classic and System palettes, slides, tanks, progress bars, knobs and meters (2026-12-29, issue #325)
            ["Round Button"] = ("stdBool", 3100),
            ["Square Button"] = ("stdBool", 3101),
            ["Flat Round Button"] = ("stdBool", 3102),
            ["Flat Square Button"] = ("stdBool", 3103),
            ["Round Light"] = ("stdBool", 3104),
            ["Square Light"] = ("stdBool", 3105),
            ["Round Radio Button"] = ("stdBool", 3106),
            ["Square Radio Button"] = ("stdBool", 3107),
            ["Horizontal Switch"] = ("stdBool", 3108),
            ["Vertical Switch"] = ("stdBool", 3109),
            ["Horizontal Toggle Switch (classic)"] = ("stdBool", 3110),
            ["Vertical Toggle Switch (classic)"] = ("stdBool", 3111),
            ["Round Push Button (profile)"] = ("stdBool", 3112),
            ["Square Push Button (profile)"] = ("stdBool", 3113),
            ["Horizontal Slide Switch"] = ("stdBool", 3114),
            ["Vertical Slide Switch (classic)"] = ("stdBool", 3115),
            ["LED Button"] = ("stdBool", 3116),
            ["Checkbox (classic)"] = ("stdBool", 3117),
            ["Round Push Button"] = ("stdBool", 3118),
            ["Square Push Button"] = ("stdBool", 3119),
            ["Round LED (classic)"] = ("stdBool", 3120),
            ["Square LED (classic)"] = ("stdBool", 3121),
            ["Labeled Round Button"] = ("stdBool", 3122),
            ["Labeled Square Button"] = ("stdBool", 3123),
            ["Labeled Rectangular Button"] = ("stdBool", 3124),
            ["Labeled Oblong Button"] = ("stdBool", 3125),
            ["Round Stop Button"] = ("stdBool", 3127),
            ["Rectangular Stop Button"] = ("stdBool", 3128),
            ["OK Button (system)"] = ("stdBool", 3130),
            ["Cancel Button (system)"] = ("stdBool", 3131),
            ["Checkbox (system)"] = ("stdBool", 3132),
            ["Radio Button (system)"] = ("stdBool", 3133),
            ["Platform Flat Square Button"] = ("stdBool", 3134),
            ["Text Button"] = ("stdBool", 21015),
            ["CheckBox (modern)"] = ("stdBool", 21924),
            ["Text Ring (classic)"] = ("stdRing", 3014),
            ["Menu Ring (classic)"] = ("stdRing", 3018),
            ["Recessed Menu Ring"] = ("stdRing", 3019),
            ["Text Ring (system)"] = ("stdRing", 3060),
            ["Pulldown Menu Ring"] = ("stdRing", 3061),
            ["Simple Vertical Slide"] = ("stdSlide", 3002),
            ["Simple Horizontal Slide"] = ("stdSlide", 3003),
            ["Vertical Slide"] = ("stdSlide", 3004),
            ["Knob (classic)"] = ("stdKnob", 3005),
            ["Vertical Pointer Slide (classic)"] = ("stdSlide", 3007),
            ["Vertical Fill Slide (classic)"] = ("stdSlide", 3009),
            ["Horizontal Slide (classic)"] = ("stdSlide", 3010),
            ["Horizontal Pointer Slide (classic)"] = ("stdSlide", 3011),
            ["Horizontal Fill Slide (classic)"] = ("stdSlide", 3012),
            ["Tank (classic)"] = ("stdSlide", 3020),
            ["Thermometer (classic)"] = ("stdSlide", 3021),
            ["Meter (classic)"] = ("stdKnob", 3030),
            ["Gauge (classic)"] = ("stdKnob", 3040),
            ["Dial (classic)"] = ("stdKnob", 3050),
            ["Atmospheric Tank (classic)"] = ("stdSlide", 3070),
            ["Horizontal Tank"] = ("stdSlide", 3071),
            ["Open Tank (shaded classic)"] = ("stdSlide", 3074),
            ["Pressure Tank (flat)"] = ("stdSlide", 3075),
            ["Knob (modern)"] = ("stdKnob", 21000),
            ["Tank (modern)"] = ("stdSlide", 21006),
            ["Thermometer (modern)"] = ("stdSlide", 21007),
            ["Meter (modern)"] = ("stdKnob", 21008),
            ["Gauge (modern)"] = ("stdKnob", 21009),
            ["Vertical Fill Slide (modern)"] = ("stdSlide", 21014),
            ["Vertical Pointer Slide (modern)"] = ("stdSlide", 21017),
            ["Horizontal Fill Slide (modern)"] = ("stdSlide", 21100),
            ["Horizontal Pointer Slide (modern)"] = ("stdSlide", 21101),
            ["Horizontal Progress Bar (modern)"] = ("stdSlide", 21102),
            ["Vertical Progress Bar (modern)"] = ("stdSlide", 21104),
            ["Horizontal Graduated Bar"] = ("stdSlide", 21106),
            ["Vertical Graduated Bar"] = ("stdSlide", 21107),
            ["Dial (modern)"] = ("stdKnob", 21732),
            ["Atmospheric Tank (modern)"] = ("stdSlide", 21751),
            ["Open Tank (flat classic)"] = ("stdSlide", 21752),
            ["Pressure Tank (shaded)"] = ("stdSlide", 21753),
            ["Vertical Pointer Slide (system)"] = ("stdSlide", 21901),
            ["Horizontal Pointer Slide (system)"] = ("stdSlide", 21902),
            ["Vertical Slide (system)"] = ("stdSlide", 21903),
            ["Horizontal Slide (system)"] = ("stdSlide", 21904),
            ["Vertical Progress Bar (system)"] = ("stdSlide", 21909),
            ["Horizontal Progress Bar (system)"] = ("stdSlide", 21910),
            ["Horizontal Scrollbar"] = ("scrollbar", 21110),
            ["Vertical Scrollbar"] = ("scrollbar", 21111),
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
    /// names (vi2aixml.set_typedef_ctls), a link block pylabview could not read (Reader.links_not_carried),
    /// or what the panel shows beside its controls and no trailer carries (panel_objects.not_carried), as an
    /// XML comment.</summary>
    private static readonly Regex NotCarried = new(@"<!--\s*vi2aixml:\s*(?<what>look|typedef|panel|link) not carried:\s*(?<line>.*?)\s*-->",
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
    /// <c>typedefNotCarried</c> for a typedef instance that would come back as a plain copy of its type,
    /// <c>linkNotCarried</c> for a link block that could not be read, and
    /// <c>panelNotCarried</c> for a tab control, picture, splitter ... - nothing where the export carries everything.
    /// </summary>
    internal static IEnumerable<(string Key, JsonNode? Value)> NotCarriedFields(string aixmlPath, bool notes)
    {
        foreach (var (what, note) in new[] { ("look", NotCarriedNote), ("typedef", TypedefNotCarriedNote),
                                            ("panel", PanelNotCarriedNote), ("link", LinkNotCarriedNote) })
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

    internal const string LinkNotCarriedNote =
        "pylabview could not read these links of the file (pylv_extract names the record it stopped at in " +
        "rawFallbackWarnings), so this export misses them: a node listed here comes back NOT LINKED from a " +
        "composed VI. Edit the original with lvai_edit_vi and regenerate: false, and report the file as a defect.";

    internal const string PanelNotCarriedNote =
        "The front panel shows these beside its controls, and the export does not carry them: a VI composed " +
        "from it has lost them. Edit such a VI in place (pylv_route), or tell the user what goes.";

    internal const string NotCarriedNote =
        "These controls' palette look is not in the export: composed again they come back as the default " +
        "Boolean (Push Button, Round LED as indicator) or Text Ring. To keep a supplied panel use " +
        "lvai_graft_diagram; look= names the looks the composer builds.";
}
