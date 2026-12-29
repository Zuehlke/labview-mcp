using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Tools;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A front-panel control or indicator given the LOOK of a custom <c>.ctl</c> - Fuse Design
/// System's <c>vi.lib\NXG_controls</c> above all (issue #139). AIXML carries a data type and no
/// control file, and those NXG controls are plain custom controls, not typedefs, so the binding
/// tools (which check a typedef link in the saved file) cannot place them either.
///
/// MEASURED 2026-11-19 on a composed VI with int32, double, Boolean, string, enum and error-cluster
/// terminals: <c>{LV.Control}</c> <c>Replace</c> with the NXG <c>.ctl</c> answered error 0 for all
/// nine, and the saved VI KEPT every label, data type (an int32 stays I32 against the NXG numeric,
/// which is a DBL), connector-pane slot, enum item and default value, ran with the same outputs,
/// and its front-panel heap carried five colours that only the NXG controls hold. So the route is
/// the one NI Vision's Image Display already takes: compose (or keep) the plain control, then
/// Replace it from the <c>.ctl</c> and save in place.
///
/// Two ways to ask: a <c>ctl="…"</c> attribute on a Control or Indicator (any custom control; a
/// path, absolute or relative to the LabVIEW installation), stripped before the document reaches
/// the composer - and <c>controlStyle</c>, which maps each terminal by type
/// and direction to a control of a PALETTE: Fuse or Silver by role (<see cref="RoleCtl"/>), any folder
/// of .ctl files by what its files hold (<see cref="PickFromCatalogue"/>). On pylabview the composer
/// BUILDS such a control from the .ctl's own object since 2026-12-18 (issue #259: a Replace kept the
/// classic control's colours, sizes and layout); the Replace below is the fallback.
/// </summary>
internal static class ControlLook
{
    /// <summary>The Fuse Design System style; "nxg" and the palette's own name are aliases.</summary>
    internal const string Fuse = "fuse";
    internal const string Silver = "silver";

    internal const string StyleParameterDescription = """
        Give every Control and Indicator the look of a control PALETTE, chosen per type and direction
        (error in/out, numerics, Booleans - a control named stop gets the Stop Button -, strings,
        paths, enums, timestamps). "fuse" and "silver" also build a 1D ARRAY and a CLUSTER, nested
        too, from the palette's own shell with its controls inside; from any other folder those
        come only from a .ctl of exactly their type.
        "fuse" (alias "nxg"): Fuse Design System, vi.lib\NXG_controls. "silver": vi.lib\silver_ctls.
        ANY OTHER PALETTE: the path of a folder of .ctl files (absolute, or relative to the LabVIEW
        folder or its vi.lib/user.lib) - a vendor's palette or your own; each .ctl is read for its
        type and object, and the best one per terminal is taken. "modern"/"default": LabVIEW's
        default controls (as omitted). lvai_generate_vi on pylabview BUILDS each control from its .ctl's own object,
        as a palette drop builds it (no classic colours, sizes or layout carried over; step
        `customControlsComposed`); what cannot be built so is composed
        plain and REPLACED from its .ctl (step `controlLook`). A single control takes
        ctl="<path to .ctl>" in the AIXML instead; an explicit ctl wins over the style.
        """;

    /// <summary>
    /// A control style: a FOLDER of .ctl files. A NAMED palette (Fuse, Silver) carries the suffix of
    /// its file names and is mapped by role (<see cref="RoleCtl"/>, the measured choices); any other
    /// folder is mapped from its catalogue (<see cref="PickFromCatalogue"/>).
    /// </summary>
    internal sealed record ControlStyle(string Name, string Folder, string? Suffix);

    /// <summary>One .ctl of a palette folder, read by ctl_catalogue.py.</summary>
    internal sealed record CtlEntry(string Path, string Name, bool Indicator, string? Type, string? Class, bool Typedef);

    /// <summary>
    /// The style a controlStyle value names, or null for LabVIEW's default; a refusal for a name it
    /// does not know. LabVIEW's built-in Modern, System and Classic palettes hold no .ctl files: their
    /// objects are style ids LabVIEW draws (look= carries some of them), so "system" and "classic"
    /// are refused by name rather than mapped to something else.
    /// </summary>
    internal static (ControlStyle? Style, string? Refusal) ResolveStyle(string? style, string? labviewRoot)
    {
        if (string.IsNullOrWhiteSpace(style)) return (null, null);
        var s = style.Trim();
        var k = s.ToLowerInvariant();
        if (k is "default" or "none" or "modern") return (null, null);
        (string Name, string Sub, string Suffix)? named =
            k is "fuse" or "nxg" or "fuse design system" or "nxg style" ? (Fuse, "NXG_controls", "NI_NXG")
            : k is "silver" ? (Silver, "silver_ctls", "NI_Silver")
            : null;
        if (named is { } n)
        {
            var folder = labviewRoot is null ? null : Path.Combine(labviewRoot, "vi.lib", n.Sub);
            return folder is not null && Directory.Exists(folder)
                ? (new ControlStyle(n.Name, folder, n.Suffix), null)
                : (null, $"controlStyle \"{n.Name}\" needs vi.lib\\{n.Sub} in the LabVIEW in use" +
                         (labviewRoot is null ? ", and no LabVIEW installation was found." : $"; '{labviewRoot}' has none."));
        }
        if (k is "system" or "classic")
            return (null, $"controlStyle \"{s}\": LabVIEW's {s} palette holds no .ctl files - its objects are " +
                          "built into LabVIEW - so it cannot be mapped yet. Known: \"fuse\", \"silver\", \"modern\", " +
                          "or the path of a folder of .ctl files.");
        var dir = s.Replace('/', '\\');
        var candidates = Path.IsPathRooted(dir) ? [dir]
            : labviewRoot is null ? Array.Empty<string>()
            : new[] { Path.Combine(labviewRoot, dir), Path.Combine(labviewRoot, "vi.lib", dir), Path.Combine(labviewRoot, "user.lib", dir) };
        var found = candidates.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists);
        if (found is not null && Directory.EnumerateFiles(found, "*.ctl", SearchOption.AllDirectories).Any())
            return (new ControlStyle(Path.GetFileName(found.TrimEnd('\\')), found, null), null);
        return (null, $"controlStyle '{s}' is not known: \"fuse\" (alias \"nxg\"), \"silver\", \"modern\" (the " +
                      "default), or the path of a folder of .ctl files" +
                      (found is not null ? $" - '{found}' holds no .ctl file." : "."));
    }

    /// <summary>One control to replace: its label, the .ctl, and what asked for it.</summary>
    internal sealed record Replacement(string Label, string Ctl, string Origin, bool IsIndicator,
                                       bool IsConstant = false, bool ArrayElement = false)
    {
        /// <summary>
        /// Another ctl= constant of the document carries this label, or it has none. The COMPOSER binds each constant on
        /// its own element, so for it that is nothing; the Replace helper finds a constant by its label
        /// and cannot tell them apart, so one left to it is reported, not replaced.
        /// </summary>
        public bool SharedLabel { get; init; }
    }

    /// <summary>The helper that replaces a diagram CONSTANT by its label (ctl= on a Constant).</summary>
    internal const string ConstantHelperFileName = "lvbd_replace_constant.xml";

    /// <summary>
    /// The helper that replaces the ELEMENT of an ARRAY control (ctl= on an array Control or
    /// Indicator). Replacing the whole array control from an element typedef turned
    /// array{cluster} into the scalar cluster and broke every wire to it, while lvai_generate_vi
    /// answered ok (measured 2026-11-30, Process Samples of the week test).
    /// </summary>
    internal const string ArrayElementHelperFileName = "lvai_replace_array_element.xml";

    /// <summary>True for an AIXML array type literal (array{...}).</summary>
    internal static bool IsArrayType(string? type) =>
        type is not null && Regex.IsMatch(type.Trim(), @"^array\s*\{", RegexOptions.IgnoreCase);

    /// <summary>The key a constant's type is kept under in <see cref="TypesOf"/>, apart from the panel's labels.</summary>
    internal static string ConstantKey(string label) => "constant:" + label;

    /// <summary>
    /// The key a control's DISPLAY FORMAT (format=, as the reader writes it - absent for the
    /// default) is kept under in <see cref="TypesOf"/>. Measured 2026-12-01: {LV.Control} Replace
    /// from a PLAIN typedef keeps the format the control had; from a STRICT typedef the control
    /// takes the .ctl's (docs/aixml-reference.md "Display format") - reported, never set back.
    /// </summary>
    internal static string FormatKey(string label) => "format:" + label;

    /// <summary>The document to compose and what to replace afterwards; Refusal when nothing may be written.</summary>
    internal sealed record Plan(string Aixml, IReadOnlyList<Replacement> Replacements,
                                IReadOnlyList<JsonObject> Skipped, string? Refusal);

    private static readonly Regex Tag = new(@"<(Control|Indicator|Constant)\b(?<attrs>[^>]*?)(?<end>/?>)",
                                            RegexOptions.Compiled);
    private static readonly Regex Attr = new(@"\s(?<name>[A-Za-z_][\w.\-]*)\s*=\s*""(?<value>[^""]*)""",
                                             RegexOptions.Compiled);
    private static readonly Regex CtlAttr = new(@"\sctl\s*=\s*""[^""]*""", RegexOptions.Compiled);

    /// <summary>
    /// The replacements a document asks for (its ctl attributes, then <paramref name="controlStyle"/>
    /// for every terminal without one), and the document with every ctl attribute removed. The text
    /// is rewritten in place, attribute by attribute - nothing else in it changes.
    /// </summary>
    /// <param name="keepTypedefCtl">On pylabview: keep each ctl= in the document, as the
    /// resolved absolute path, so the COMPOSER binds a typedef in the file (TypedefBoundPrefix) or
    /// builds a custom control from its .ctl (CustomComposedPrefix) - and WRITE one for every control
    /// the style maps; a replacement is still listed, and dropped once the composer's report names it.</param>
    /// <param name="catalogue">The .ctl files of a style folder that is no named palette
    /// (<see cref="CatalogueAsync"/>); unused for Fuse and Silver.</param>
    internal static Plan Rewrite(string aixml, string? controlStyle, string? labviewRoot, bool keepTypedefCtl = false,
                                 IReadOnlyList<CtlEntry>? catalogue = null)
    {
        var (style, styleRefusal) = ResolveStyle(controlStyle, labviewRoot);
        if (styleRefusal is not null) return new Plan(aixml, [], [], styleRefusal);

        var replacements = new List<Replacement>();
        var skipped = new List<JsonObject>();
        string? refusal = null;
        var rewritten = Tag.Replace(aixml, m =>
        {
            var attrs = Attr.Matches(m.Groups["attrs"].Value)
                .GroupBy(a => a.Groups["name"].Value)
                .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups["value"].Value));
            var indicator = m.Groups[1].Value == "Indicator";
            // A CONSTANT takes ctl= too (2026-11-29): with a typedef .ctl it becomes an instance of
            // it - the typedef CONSTANT AIXML has no word for. It takes no controlStyle.
            var constant = m.Groups[1].Value == "Constant";
            var label = ConstantTools.Unescape(attrs.GetValueOrDefault("_name") ?? "", keepSeparators: false);
            if (attrs.TryGetValue("ctl", out var ctl))
            {
                var resolved = ResolveCtl(ConstantTools.Unescape(ctl, keepSeparators: false), labviewRoot);
                if (resolved is null)
                    refusal ??= $"{m.Groups[1].Value} '{label}': ctl=\"{ctl}\" names no .ctl file" +
                                (ResolveCtl(ctl, labviewRoot) is { } unescaped
                                    // the file is there, the spelling is not AIXML's (ATM run 41, 2026-12-25)
                                    ? $" as AIXML reads it: a backslash in an attribute is \\5C. Write{CtlAttribute(unescaped)}."
                                    : " (an absolute path with every backslash written \\5C, " +
                                      "C:\\5CProject\\5CMode.ctl, or one relative to the LabVIEW folder such as " +
                                      "vi.lib\\5CNXG_controls\\5CString\\5CString Control NI_NXG.ctl).");
                else if (label.Length == 0 && !(constant && keepTypedefCtl))
                    refusal ??= $"A {m.Groups[1].Value} with ctl=\"{ctl}\" has no _name: the control is found by its label.";
                else if (constant && !keepTypedefCtl && IsArrayType(attrs.GetValueOrDefault("type")))
                    refusal ??= $"Constant '{label}': ctl= on an ARRAY constant is not supported - a .ctl names the " +
                                "element type, and replacing the whole constant from it would make it a scalar. " +
                                "Bind the array's element typedef in the .ctl itself (an array typedef), or wire the " +
                                "constant from a typedef-bound control.";
                else
                    // ctl= ON AN ARRAY names the ELEMENT's typedef: the element is replaced, never the
                    // array (2026-11-30). The composer binds it in the file, a constant's too (2026-12-25)
                    replacements.Add(new Replacement(label, resolved, "ctl", indicator, constant,
                                                     ArrayElement: IsArrayType(attrs.GetValueOrDefault("type"))));
                var keep = keepTypedefCtl && resolved is not null && (label.Length > 0 || constant);
                return m.Value.Replace(CtlAttr.Match(m.Value).Value, keep ? CtlAttribute(resolved!) : "",
                                       StringComparison.Ordinal);
            }
            if (style is not null && label.Length > 0 && !constant)
            {
                var type = attrs.GetValueOrDefault("type") ?? "";
                var file = style.Suffix is not null
                    ? RoleCtl(style, type, indicator, label)
                    : PickFromCatalogue(catalogue ?? [], type, indicator, label, containers: keepTypedefCtl);
                if (attrs.TryGetValue("style", out var own) && own.Length > 0 && !MechanicalAction.IsAction(own))
                    skipped.Add(new JsonObject { ["control"] = label, ["reason"] = $"it has style \"{own}\", which is kept" });
                else if (attrs.ContainsKey("look") && !attrs.ContainsKey("palette"))       // beside palette= it is only the stand-in
                    skipped.Add(new JsonObject { ["control"] = label, ["reason"] = $"it has look \"{attrs["look"]}\", which is kept" });
                else if (file is not null)
                {
                    replacements.Add(new Replacement(label, file, "controlStyle", indicator));
                    // on pylabview the COMPOSER builds it from the .ctl's own object (issue #259)
                    if (keepTypedefCtl)
                        return m.Value[..(m.Groups["end"].Index - m.Index)].TrimEnd() + CtlAttribute(file) + m.Groups["end"].Value;
                }
                else if (keepTypedefCtl && PaletteShell(style, type) is { } shell)
                    // an ARRAY or CLUSTER of a named palette (issue #295): built by the composer
                    // from the shell and the palette's controls. No Replace is listed - LabVIEW's
                    // takes the shell's own (empty) type, so it is no fallback here
                    return m.Value[..(m.Groups["end"].Index - m.Index)].TrimEnd() + CtlAttribute(shell) +
                           PathAttribute(PaletteAttribute, PaletteRoles(style, indicator)) + m.Groups["end"].Value;
                else
                    skipped.Add(new JsonObject { ["control"] = label, ["type"] = type,
                                                 ["reason"] = $"no {style.Name} control for this type" });
            }
            return m.Value;
        });
        // A CONSTANT IS FOUND BY ITS LABEL, and the helper replaces ONE per label: two ctl=
        // constants sharing a label left the other one bare, in silence - 2 of 3 `Mode` constants
        // of a generated test kept their coercion dots (measured 2026-11-30). Refused by name.
        // ONLY LabVIEW'S REPLACE NEEDS THAT: the composer binds each constant on its own element, and a
        // state machine names one message typedef in every frame - ATM run 44 (2026-12-25) had five
        // VIs refused at once. With the composer binding, sharers are marked and go through - and so is
        // a constant with NO label, as nearly every state constant of NI's examples has none.
        if (keepTypedefCtl)
        {
            var shared = replacements.Where(r => r.IsConstant).GroupBy(r => r.Label, StringComparer.Ordinal)
                .Where(g => g.Count() > 1 || g.Key.Length == 0).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            replacements = [.. replacements.Select(r => r.IsConstant && shared.Contains(r.Label) ? r with { SharedLabel = true } : r)];
        }
        else if (refusal is null && replacements.Where(r => r.IsConstant).GroupBy(r => r.Label, StringComparer.Ordinal)
                .FirstOrDefault(g => g.Count() > 1) is { } twice)
            refusal = $"{twice.Count()} constants with ctl= share the label '{twice.Key}': a constant is found by " +
                      "its label and only one of them would be bound. Give each a _name of its own " +
                      $"('{twice.Key}', '{twice.Key} 2', ...).";
        return refusal is not null
            ? new Plan(aixml, [], [], refusal)
            : new Plan(rewritten, replacements, skipped, null);
    }

    /// <summary>
    /// The prefix of the composer's report line for a typedef instance it composed BOUND in the file
    /// (<c>typedefBound control|label|path</c> or <c>constant|...</c>, 2026-12-05): a holder of class
    /// typeDef and its TDCC/VICC links, as LabVIEW writes them, so no {LV.Control} Replace and no
    /// LabVIEW save is needed for it. <c>typedefNotBound kind|label|why</c> names one left to Replace.
    /// </summary>
    internal const string TypedefBoundPrefix = "typedefBound ";

    /// <summary>(is a constant, label, .ctl) of every instance a composer report names bound.</summary>
    internal static List<(bool IsConstant, string Label, string Ctl)> BoundByComposer(JsonArray? report) =>
        report is null ? [] :
        [.. report.Select(r => r?.GetValue<string>() ?? "")
                  .Where(r => r.StartsWith(TypedefBoundPrefix, StringComparison.Ordinal))
                  .Select(r => r[TypedefBoundPrefix.Length..].Split('|', 3))
                  .Where(p => p.Length == 3 && (p[1].Length > 0 || p[0] == "constant"))
                  .Select(p => (p[0] == "constant", p[1], p[2]))];

    /// <summary>
    /// What is left for LabVIEW's Replace once the composer's report names what it bound. ONE replacement
    /// leaves per report line, by kind, label and .ctl: two constants may share a label, and one bound
    /// must not hide the other that was not.
    /// </summary>
    internal static List<Replacement> LeftAfterBinding(IReadOnlyList<Replacement> replacements,
                                                       IReadOnlyList<(bool IsConstant, string Label, string Ctl)> bound)
    {
        List<Replacement> left = [.. replacements];
        foreach (var (isConstant, label, ctl) in bound)
        {
            var i = left.FindIndex(r => r.IsConstant == isConstant && r.Label == label
                                        && string.Equals(r.Ctl, ctl, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) left.RemoveAt(i);
        }
        return left;
    }

    /// <summary>A .ctl named absolutely or relative to the LabVIEW folder (or its vi.lib), or null.</summary>
    internal static string? ResolveCtl(string ctl, string? labviewRoot)
    {
        ctl = ctl.Trim().Replace('/', '\\');
        if (!ctl.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase)) return null;
        if (ctl.StartsWith("<vilib>", StringComparison.OrdinalIgnoreCase))
            ctl = "vi.lib" + ctl["<vilib>".Length..];
        if (Path.IsPathRooted(ctl)) return File.Exists(ctl) ? Path.GetFullPath(ctl) : null;
        if (labviewRoot is null) return null;
        return new[] { Path.Combine(labviewRoot, ctl), Path.Combine(labviewRoot, "vi.lib", ctl) }
            .Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    private static readonly HashSet<string> Numerics =
        ["int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "single", "double", "extended"];

    private const string ErrorCluster = "cluster{bool.status,int32.code,string.source}";

    /// <summary>A ctl attribute naming <paramref name="path"/> as AIXML spells it (a backslash is \5C).</summary>
    private static string CtlAttribute(string path) => PathAttribute("ctl", path);

    private static string PathAttribute(string name, string path) =>
        $" {name}=\"{path.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("\\", "\\5C", StringComparison.Ordinal)}\"";

    private static string Squeezed(string type) => Regex.Replace(type.Trim(), @"\s+", "");

    private static bool IsEnum(string t) => Regex.IsMatch(t, @"^u?int(8|16|32)\{.*\}$");

    /// <summary>
    /// The control of a NAMED palette (Fuse, Silver: the same folders, file names ending in the
    /// palette's suffix) for an AIXML type, as a full path, or null where it has none that keeps the
    /// type (a refnum; an array or a cluster, which <see cref="PaletteShell"/> answers for the composer). An indicator the palette has no file for takes the
    /// control's (Silver has no File Path Indicator) - the composer flips it, as a part of the other
    /// direction is flipped. The Fuse choices were measured to keep type, direction, label and pane
    /// slot (2026-11-19).
    /// </summary>
    internal static string? RoleCtl(ControlStyle style, string type, bool indicator, string label)
    {
        var t = Squeezed(type);
        string[] names = t == ErrorCluster ? [indicator ? @"ArrayMatrixCluster\Error Out" : @"ArrayMatrixCluster\Error In"]
            : Numerics.Contains(t) ? (indicator ? [@"Numeric\Numeric Indicator", @"Numeric\Numeric Control"] : [@"Numeric\Numeric Control"])
            : IsEnum(t) ? [@"RingEnum\Enum"]
            : t == "bool" ? (indicator ? [@"Boolean\LED"]
                : Regex.IsMatch(label.Trim(), "^stop$", RegexOptions.IgnoreCase) ? [@"Boolean\Stop Button", @"Boolean\Push Button"]
                : [@"Boolean\Push Button"])
            : t == "string" ? (indicator ? [@"String\String Indicator", @"String\String Control"] : [@"String\String Control"])
            : t == "path" ? (indicator ? [@"String\File Path Indicator", @"String\File Path Control"] : [@"String\File Path Control"])
            : t == "timestamp" ? (indicator ? [@"Numeric\Time Stamp Indicator", @"Numeric\Time Stamp Control"] : [@"Numeric\Time Stamp Control"])
            : [];
        // NO ARRAYS OR OTHER CLUSTERS: a palette's Array or Cluster holds content of its own (an
        // array{double.Numeric}); on Replace it became the terminal's type (measured 2026-11-19)
        return names.Select(n => Path.Combine(style.Folder, $"{n} {style.Suffix}.ctl")).FirstOrDefault(File.Exists);
    }

    /// <summary>The attribute that hands the composer the palette's control per role (PALETTE_ATTR there).</summary>
    internal const string PaletteAttribute = "paletteParts";

    /// <summary>The empty array or cluster shell of a NAMED palette for an AIXML type, or null (issue #295).</summary>
    internal static string? PaletteShell(ControlStyle style, string type)
    {
        var name = IsArrayType(type) ? "Array"
            : Squeezed(type).StartsWith("cluster{", StringComparison.Ordinal) ? "Cluster" : null;
        if (name is null || style.Suffix is null) return null;
        var file = Path.Combine(style.Folder, "ArrayMatrixCluster", $"{name} {style.Suffix}.ctl");
        return File.Exists(file) ? file : null;
    }

    /// <summary>
    /// "role=path|role=path": the palette's control for everything an array or cluster may hold, by
    /// the roles the composer's _palette_role answers. The scalars are <see cref="RoleCtl"/>'s
    /// choices, so a field looks as the same control does beside the cluster.
    /// </summary>
    internal static string PaletteRoles(ControlStyle style, bool indicator)
    {
        string? Shell(string name)
        {
            var file = Path.Combine(style.Folder, "ArrayMatrixCluster", $"{name} {style.Suffix}.ctl");
            return File.Exists(file) ? file : null;
        }
        (string Role, string? Ctl)[] roles =
        [
            ("cluster", Shell("Cluster")), ("array", Shell("Array")),
            ("numericArray", Shell("Array - Numeric")), ("stringArray", Shell("Array - String")),
            ("error", RoleCtl(style, ErrorCluster, indicator, "")), ("numeric", RoleCtl(style, "double", indicator, "")),
            ("enum", RoleCtl(style, "uint16{a}", indicator, "")), ("bool", RoleCtl(style, "bool", indicator, "")),
            ("stop", RoleCtl(style, "bool", indicator, "stop")), ("string", RoleCtl(style, "string", indicator, "")),
            ("path", RoleCtl(style, "path", indicator, "")), ("timestamp", RoleCtl(style, "timestamp", indicator, "")),
        ];
        return string.Join("|", roles.Where(r => r.Ctl is not null).Select(r => $"{r.Role}={r.Ctl}"));
    }

    /// <summary>
    /// The best .ctl of a palette CATALOGUE for an AIXML type: one whose object is of the type's own
    /// class (a numeric field is a stdNum - never a knob, slide or listbox), then of the terminal's
    /// direction, then whose name says its role (Numeric Control, LED, Stop Button, Error Out ...),
    /// then the shortest name. A cluster or array only of EXACTLY its type, and only where
    /// <paramref name="containers"/> (the composer builds it from the .ctl, which a Replace does not).
    /// </summary>
    internal static string? PickFromCatalogue(IReadOnlyList<CtlEntry> catalogue, string type, bool indicator, string label,
                                              bool containers)
    {
        var t = Squeezed(type);
        var stop = Regex.IsMatch(label.Trim(), "^stop$", RegexOptions.IgnoreCase);
        var dir = indicator ? "indicator" : "control";
        (Func<CtlEntry, bool> Fits, string[] Words)? role =
            t == ErrorCluster ? (e => e.Class == "stdClust" && Squeezed(e.Type!) == ErrorCluster, [indicator ? "error out" : "error in", "error"])
            : Numerics.Contains(t) ? (e => e.Class == "stdNum" && Numerics.Contains(Squeezed(e.Type!)), ["numeric " + dir, dir, "numeric"])
            : IsEnum(t) ? (e => e.Class == "stdRing" && IsEnum(Squeezed(e.Type!)), ["enum"])
            : t == "bool" ? (e => e.Class == "stdBool" && e.Type == "bool",
                             indicator ? ["led", "indicator", "lamp", "light"] : stop ? ["stop button", "stop"] : ["push button", "button"])
            : t == "string" ? (e => e.Class == "stdString" && e.Type == "string", ["string " + dir, "string"])
            : t == "path" ? (e => e.Class == "stdPath" && e.Type == "path", ["path " + dir, "path"])
            : t == "timestamp" ? (e => e.Class == "absTime" && e.Type == "timestamp", ["time stamp", "timestamp"])
            : containers && (t.StartsWith("cluster{", StringComparison.Ordinal) || t.StartsWith("array", StringComparison.Ordinal))
                ? (e => e.Class is "stdClust" or "indArr" && Squeezed(e.Type!) == t, [dir])
            : null;
        if (role is not { } r) return null;
        int Words(CtlEntry e)
        {
            var name = e.Name.ToLowerInvariant();
            var i = Array.FindIndex(r.Words, w => name.Contains(w, StringComparison.Ordinal));
            // a Boolean that is not the stop button is no Stop button, and frameless is a variant
            return (i < 0 ? r.Words.Length : i) + (!stop && t == "bool" && name.Contains("stop", StringComparison.Ordinal) ? 5 : 0)
                   + (name.Contains("frameless", StringComparison.Ordinal) ? 2 : 0);
        }
        return catalogue.Where(e => e.Type is not null && r.Fits(e))
            .OrderBy(e => e.Indicator == indicator ? 0 : 1).ThenBy(Words).ThenBy(e => e.Name.Length)
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .Select(e => e.Path).FirstOrDefault();
    }

    /// <summary>
    /// The .ctl files of a palette folder with their types, read by ctl_catalogue.py (no LabVIEW) and
    /// kept under the cache folder, keyed by the folder and the count, sizes and times of its .ctl
    /// files - a sweep of Silver's 120 files takes about 30 s, a cached one nothing.
    /// </summary>
    internal static async Task<(IReadOnlyList<CtlEntry>? Entries, string? Problem)> CatalogueAsync(
        string folder, int timeoutSeconds, CancellationToken ct)
    {
        var files = Directory.EnumerateFiles(folder, "*.ctl", SearchOption.AllDirectories).ToList();
        var stamp = string.Join("|", files.Order(StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var i = File.Info(f);
            return $"{f}:{i.Length}:{i.LastWriteTimeUtc.Ticks}";
        }));
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(folder).ToLowerInvariant() + "\n" + stamp)))[..24];
        var cache = Path.Combine(CacheDirectory.Root, "ctl-catalogue", hash + ".json");
        if (File.Exists(cache))
        {
            try { return (Parse(JsonNode.Parse(File.ReadAllText(cache)) as JsonArray), null); }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { }
        }
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            return (null, "The pylabview bundle that reads the .ctl files is missing: " + missing);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "ctl_catalogue.py"),
                                           [folder], timeoutSeconds, ct);
        var json = run.StdOut.Split('\n').LastOrDefault(l => l.TrimStart().StartsWith('{'));
        if (run.ExitCode != 0 || json is null || JsonNode.Parse(json) is not JsonObject o || o.FirstOrDefault().Value is not JsonArray list)
            return (null, "ctl_catalogue.py could not read the folder: " + (run.StdErr.Length > 0 ? run.StdErr.Trim() : "no answer"));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, list.ToJsonString());
        }
        catch (IOException) { }
        return (Parse(list), null);

        static List<CtlEntry> Parse(JsonArray? list) =>
            [.. (list ?? []).OfType<JsonObject>().Select(e => new CtlEntry(
                e["path"]!.GetValue<string>().Replace('/', '\\'), e["name"]?.GetValue<string>() ?? "",
                e["indicator"]?.GetValue<bool>() ?? false, e["type"]?.GetValue<string>(), e["class"]?.GetValue<string>(),
                e["typedef"]?.GetValue<bool>() ?? false))];
    }

    /// <summary>
    /// The data type and default each of these .ctl files holds, as AIXML literals - read by
    /// ctl_catalogue.py, no LabVIEW. A file it cannot read is left out.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, (string Type, string Value)>> CtlTypesAsync(
        IReadOnlyList<string> ctls, int timeoutSeconds, CancellationToken ct)
    {
        var types = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        if (AixmlComposer.Locate(out _) is not { } setup) return types;
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "ctl_catalogue.py"),
                                           [.. ctls.Distinct(StringComparer.OrdinalIgnoreCase)], timeoutSeconds, ct);
        var json = run.StdOut.Split('\n').LastOrDefault(l => l.TrimStart().StartsWith('{'));
        if (run.ExitCode != 0 || json is null || JsonNode.Parse(json) is not JsonObject o) return types;
        foreach (var (path, list) in o)
            if ((list as JsonArray)?.FirstOrDefault() is JsonObject e && e["type"]?.GetValue<string>() is { } type
                && e["value"]?.GetValue<string>() is { } value)
                types[path] = (type, value);
        return types;
    }

    /// <summary>
    /// The composer's report line for a control it BUILT from its .ctl's own object
    /// (<c>customControl control|label|path</c>, issue #259) - no Replace follows for it;
    /// <c>customControlNotComposed control|label|why</c> names one left to LabVIEW's Replace.
    /// </summary>
    internal const string CustomComposedPrefix = "customControl ";
    internal const string CustomNotComposedPrefix = "customControlNotComposed ";

    /// <summary>A field or element of a palette container the palette has no control for: LabVIEW's own look.</summary>
    internal const string CustomClassicPartPrefix = "customControlClassicPart ";

    /// <summary>(label, .ctl or why) of every line of the report starting with <paramref name="prefix"/>.</summary>
    internal static List<(string Label, string Detail)> CustomByComposer(JsonArray? report, string prefix = CustomComposedPrefix) =>
        report is null ? [] :
        [.. report.Select(r => r?.GetValue<string>() ?? "")
                  .Where(r => r.StartsWith(prefix, StringComparison.Ordinal))
                  .Select(r => r[prefix.Length..].Split('|', 3))
                  .Where(p => p.Length == 3 && p[1].Length > 0)
                  .Select(p => (p[1], p[2]))];

    /// <summary>
    /// The `controlLook` step: each control of <paramref name="replacements"/> replaced from its .ctl
    /// by the Replace helper (lvai_replace_image_display.vi - one control, found by its label) and
    /// the VI saved in place, then VERIFIED from the file: every replaced control still has its
    /// data type (read with the pylabview reader before and after), and its look arrived - the
    /// colours its .ctl carries and the VI did not are in the saved panel (`lookColoursArrived`).
    /// Compiled code a save brought in is stripped again. Never throws for a LabVIEW refusal.
    /// </summary>
    internal static async Task<JsonObject> RunAsync(string viPath,
                                                    IReadOnlyList<Replacement> replacements,
                                                    int timeoutSeconds, CancellationToken ct)
    {
        var full = Path.GetFullPath(viPath);
        var step = new JsonObject { ["step"] = "controlLook", ["backend"] = AixmlBackend.PyLabview };
        // AN ARRAY CONSTANT the composer did not bind (a library's typedef, ...): LabVIEW's Replace takes
        // the whole constant and would make it a scalar, so it stays a plain copy - said, not a failure
        var plain = replacements.Where(r => r is { IsConstant: true, ArrayElement: true }).ToList();
        if (plain.Count > 0)
        {
            replacements = [.. replacements.Except(plain)];
            step["arrayConstantsNotBound"] = new JsonArray([.. plain.Select(r => (JsonNode)new JsonObject
            {
                ["constant"] = r.Label, ["ctl"] = r.Ctl,
                ["reason"] = "only the composer binds an array constant's element typedef; its report line " +
                             $"`typedefNotBound constant|{r.Label}|...` says why it did not. The constant is a " +
                             "plain copy of the type, and a wire to a typedef terminal shows a coercion dot.",
            })]);
        }
        // SEVERAL ctl= CONSTANTS OF ONE LABEL that the composer left: the helper would replace whichever
        // it finds, perhaps one already bound - said by name, and the step fails
        var ambiguous = replacements.Where(r => r is { IsConstant: true, SharedLabel: true }).ToList();
        if (ambiguous.Count > 0)
        {
            step["constantsSharingALabel"] = new JsonArray([.. ambiguous.Select(r => (JsonNode)new JsonObject
                { ["constant"] = r.Label, ["ctl"] = r.Ctl })]);
            return Fail(step, $"{ambiguous.Count} constant(s) with ctl= were not bound by the composer (its report line " +
                              "`typedefNotBound constant|<label>|...` says why) and have no label of their own: " +
                              "LabVIEW's Replace finds a constant by its label only, so nothing was replaced. Give each " +
                              $"a _name of its own ('{Named(ambiguous[0])}', '{Named(ambiguous[0])} 2', ...).");
        }
        static string Named(Replacement r) => r.Label.Length > 0 ? r.Label : Path.GetFileNameWithoutExtension(r.Ctl);
        if (replacements.Count == 0)
        {
            step["ok"] = true;
            step["note"] = "No control asked for a .ctl that LabVIEW has to place - nothing replaced.";
            return step;
        }
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            return Fail(step, "The pylabview bundle that reads the VI before and after is missing: " + missing);
        var (helperVi, problem) = await ComposedHelpers.EnsureAsync(DiagramCleanup.ImageDisplayHelperFileName,
                                                                    timeoutSeconds, ct);
        if (helperVi is null) return Fail(step, "The Replace helper could not be composed: " + problem);
        string? constantHelperVi = null, arrayHelperVi = null;
        if (replacements.Any(r => r.ArrayElement))
        {
            (arrayHelperVi, problem) = await ComposedHelpers.EnsureAsync(ArrayElementHelperFileName, timeoutSeconds, ct);
            if (arrayHelperVi is null)
                return Fail(step, "The array-element Replace helper could not be composed: " + problem);
        }
        if (replacements.Any(r => r.IsConstant))
        {
            (constantHelperVi, problem) = await ComposedHelpers.EnsureAsync(ConstantHelperFileName, timeoutSeconds, ct);
            if (constantHelperVi is null)
                return Fail(step, "The constant Replace helper could not be composed: " + problem);
        }

        var typesBefore = await TypesAsync(setup, full, timeoutSeconds, ct);
        var ctls = replacements.Select(r => r.Ctl).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var coloursBefore = await ColoursAsync(setup, [full, .. ctls], timeoutSeconds, ct);

        var compiledBefore = BulkTools.ContainsCompiledCode(full);
        var results = new JsonArray();
        var failed = 0;
        foreach (var r in replacements)
        {
            var entry = new JsonObject { [r.IsConstant ? "constant" : "control"] = r.Label, ["ctl"] = r.Ctl, ["origin"] = r.Origin };
            if (r.ArrayElement) entry["arrayElement"] = true;
            var run = JsonNode.Parse(await new RunTools().RunViAndReadValuesAsync(
                r.IsConstant ? constantHelperVi! : r.ArrayElement ? arrayHelperVi! : helperVi, (r.IsConstant
                    ? new JsonObject { ["vi path"] = full, ["constant label"] = r.Label, ["ctl path"] = r.Ctl }
                    : new JsonObject { ["vi path"] = full, ["control name"] = r.Label, ["ctl path"] = r.Ctl })
                .ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
            var error = CarayaRunTools.ErrorOut(run?["values"] as JsonObject);
            // a label no constant carries: 'constant found' is empty, whatever error Replace on the
            // null reference answered
            var notFound = r.IsConstant &&
                           ((run?["values"] as JsonObject)?["constant found"] as JsonObject)?["value"]?.ToString() is null or "";
            if (notFound || error?["code"]?.GetValue<int?>() is not 0)
            {
                failed++;
                entry["replaced"] = false;
                entry["code"] = error?["code"]?.DeepClone();
                entry["source"] = error?["source"]?.DeepClone();
                if (error is null) entry["helperAnswer"] = run?["note"]?.DeepClone() ?? "no answer";
            }
            else entry["replaced"] = true;
            results.Add(entry);
        }

        var typesAfter = await TypesAsync(setup, full, timeoutSeconds, ct);
        var coloursAfter = (await ColoursAsync(setup, [full], timeoutSeconds, ct)).GetValueOrDefault(full);
        var vi0 = coloursBefore.GetValueOrDefault(full);
        var typeChanged = 0;
        var formatChanged = 0;
        foreach (var entry in results.OfType<JsonObject>())
        {
            var isConstant = entry["constant"] is not null;
            var label = (entry["control"] ?? entry["constant"])!.GetValue<string>();
            var key = isConstant ? ConstantKey(label) : label;
            var ctl = entry["ctl"]!.GetValue<string>();
            if (entry["replaced"]?.GetValue<bool>() != true)
            {
                // nothing to verify on a control that was not replaced - its type and the .ctl's
                // colours (present through OTHER controls) said "kept" and "5/5" for a label the
                // panel does not have (live check, 2026-11-19)
                if (typesBefore is not null && !typesBefore.ContainsKey(key))
                    entry["reason"] = isConstant
                        ? "the diagram has no constant labelled '" + label + "'"
                        : "the panel has no control labelled '" + label + "'";
                continue;
            }
            if (typesBefore is not null && typesAfter is not null)
            {
                var before = typesBefore.GetValueOrDefault(key);
                var after = typesAfter.GetValueOrDefault(key);
                entry["type"] = after;
                if (before != after)
                {
                    typeChanged++;
                    entry["typeKept"] = false;
                    entry["typeBefore"] = before;
                }
                else entry["typeKept"] = true;
                // a display format the control had before the Replace and lost in it: a STRICT
                // typedef brings the .ctl's own (measured 2026-12-01) - report-only
                if (!isConstant && typesBefore.GetValueOrDefault(FormatKey(label)) is { } formatBefore
                    && typesAfter.GetValueOrDefault(FormatKey(label)) is var formatAfter && formatAfter != formatBefore)
                {
                    formatChanged++;
                    entry["formatKept"] = false;
                    entry["formatBefore"] = formatBefore;
                    entry["formatAfter"] = formatAfter;
                }
            }
            if (!isConstant && vi0 is not null && coloursAfter is not null && coloursBefore.GetValueOrDefault(ctl) is { } own)
            {
                var distinctive = own.Except(vi0).ToList();
                entry["lookColoursArrived"] = distinctive.Count == 0
                    ? null   // the .ctl draws in no colour the VI did not have already: nothing to see
                    : $"{distinctive.Count(coloursAfter.Contains)}/{distinctive.Count}";
            }
        }
        // WHAT THE CONTROL KEPT OF ITS OWN LOOK: the colours it is drawn in that its .ctl does not
        // carry. `lookColoursArrived` saw only that the .ctl's colours came; Replace keeping an NXG
        // indicator's classic grey fill (D2D2D2) passed it (issue #259, measured 2026-12-18)
        var controlsDone = results.OfType<JsonObject>()
            .Where(e => e["control"] is not null && e["replaced"]?.GetValue<bool>() == true && e["arrayElement"] is null)
            .Select(e => (e["control"]!.GetValue<string>(), e["ctl"]!.GetValue<string>())).ToList();
        var foreign = controlsDone.Count == 0 ? null
            : await CtlFileReplace.ForeignColoursAsync(setup, full, controlsDone, timeoutSeconds, ct);
        var withForeign = 0;
        foreach (var entry in results.OfType<JsonObject>())
            if (entry["control"]?.GetValue<string>() is { } label && foreign?.GetValueOrDefault(label) is { } left)
            {
                entry["foreignColours"] = new JsonArray([.. left.Select(c => (JsonNode)c)]);
                if (left.Count > 0) withForeign++;
            }
        step["replacements"] = results;
        if (withForeign > 0)
            step["foreignColoursNote"] = $"{withForeign} replaced control(s) still draw in colours their .ctl does not carry " +
                                         "(`foreignColours`): LabVIEW's Replace keeps the replaced control's own colours, sizes " +
                                         "and text modes where the .ctl does not set them. lvai_replace_controls builds the " +
                                         "control from its .ctl in the file instead (route \"file\", the default).";
        if (typesBefore is null || typesAfter is null)
            step["typesNotRead"] = "The pylabview reader could not read the VI, so `typeKept` was not measured.";
        if (!compiledBefore && BulkTools.ContainsCompiledCode(full))
            step["compiledCodeStripped"] = await new DiagramCleanup().StripCompiledAsync(full, timeoutSeconds, ct);

        var problems = new List<string>();
        if (failed > 0)
            problems.Add($"{failed} of {replacements.Count} control(s) were NOT replaced and keep LabVIEW's " +
                         "default look (`replaced: false`; a label the panel does not carry is the usual cause)");
        if (typeChanged > 0)
            problems.Add($"{typeChanged} replaced control(s) CHANGED DATA TYPE (`typeKept: false`): the .ctl " +
                         "holds another type, and wires to that terminal may now be broken - choose a .ctl of " +
                         "the control's own type, or regenerate the VI without it");
        if (problems.Count > 0)
            return Fail(step, string.Join(". ", problems) + ". Read `replacements`.");
        if (BulkTools.ContainsCompiledCode(full) && !compiledBefore)
            return Fail(step, "The controls were replaced and LabVIEW's save wrote COMPILED CODE; stripping it " +
                              "again failed. Read compiledCodeStripped.");
        step["ok"] = true;
        step["note"] = $"{replacements.Count} control(s) replaced from their .ctl and the VI saved in place, " +
                       "source only; every data type is unchanged. `lookColoursArrived` counts the .ctl's own " +
                       "colours found in the saved panel.";
        if (formatChanged > 0)
            step["formatNote"] = $"{formatChanged} replaced control(s) did NOT keep their format= (`formatKept: false`, " +
                                 "`formatAfter` null is the default): a STRICT typedef takes its .ctl's display " +
                                 "format on Replace. Set the format in the .ctl, or use a plain typedef, which keeps " +
                                 "the control's own.";
        return step;
    }

    /// <summary>label -> AIXML type of every Control and Indicator, read by the pylabview reader; null when it cannot.</summary>
    internal static async Task<Dictionary<string, string>?> TypesAsync(AixmlComposer.Setup setup, string vi,
                                                                       int timeoutSeconds, CancellationToken ct)
    {
        var target = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "controllook", Guid.NewGuid().ToString("n") + ".xml");
        try
        {
            var read = await AixmlComposer.ReadAsync(setup, vi, target, timeoutSeconds, ct);
            if (!read.Written) return null;
            return TypesOf(XmlFile.Load(target).Root!);
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException) { return null; }
        finally
        {
            try { File.Delete(target); } catch (IOException) { }
        }
    }

    /// <summary>label -> type of the front-panel terminals of an AIXML document.</summary>
    internal static Dictionary<string, string> TypesOf(XElement vi) =>
        vi.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator" or "Constant")
          .Select(e => (Label: (e.Name.LocalName == "Constant" ? "constant:" : "") +
                               ConstantTools.Unescape((string?)e.Attribute("_name") ?? "", keepSeparators: false),
                        Type: (string?)e.Attribute("type") ?? ""))
          .Concat(vi.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator" && e.Attribute("format") is not null)
                    .Select(e => (Label: FormatKey(ConstantTools.Unescape((string?)e.Attribute("_name") ?? "", keepSeparators: false)),
                                  Type: ConstantTools.Unescape((string?)e.Attribute("format")!, keepSeparators: false))))
          .Where(p => p.Label.Length > 0)
          .GroupBy(p => p.Label).ToDictionary(g => g.Key, g => g.First().Type);

    /// <summary>path -> front-panel colours (panel_colours.py), for the files it could read.</summary>
    internal static async Task<Dictionary<string, HashSet<string>>> ColoursAsync(
        AixmlComposer.Setup setup, IReadOnlyList<string> files, int timeoutSeconds, CancellationToken ct)
    {
        var answer = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "panel_colours.py"),
                                               files, timeoutSeconds, ct);
            var json = run.StdOut.Split('\n').LastOrDefault(l => l.TrimStart().StartsWith('{'));
            if (run.ExitCode != 0 || json is null || JsonNode.Parse(json) is not JsonObject o) return answer;
            foreach (var (path, value) in o)
                if (value is JsonArray list)
                    answer[path] = [.. list.Select(c => c!.GetValue<string>())];
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException) { }
        return answer;
    }

    private static JsonObject Fail(JsonObject step, string note)
    {
        step["ok"] = false;
        step["note"] = note;
        return step;
    }
}
