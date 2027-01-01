using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A pre-flight check over AIXML that needs no LabVIEW, deliberately covering ONLY what
/// <c>ValidateAIXML</c> was measured NOT to cover.
///
/// WHY IT EXISTS. Measured 2026-09-03 by running one small VI per case through the real validator:
/// of nine checks an author would assume are made, six are, and these are the ones that are not.
/// Two of the three are identity checks - uid uniqueness and parent resolvability - which is the
/// unlucky pattern, because they are exactly what a careful author assumes is enforced.
///
/// A FOURTH was added 2026-09-04 and is not a uid problem at all: a <c>Control</c> or
/// <c>Indicator</c> on the connector pane with no <c>connection</c> attribute comes out
/// <b>required</b>, not "unspecified". For an output that is never intended and the damage lands in
/// the CALLER - Error 1003 - so it is repaired here; for an input it is reported and left alone.
///
/// THE ONE THAT DOES REAL DAMAGE is a dangling <c>uid_parent</c>. A node authored with a parent uid
/// that exists nowhere validated, generated, and came back from LabVIEW's own export reparented to
/// <c>root</c>. For a node meant to sit inside a For Loop that moves the computation OUT of the
/// loop, changes what the diagram does, and reports nothing at any stage - validate, convert, run.
/// Only a re-export shows it.
///
/// WHAT IT DELIBERATELY DOES NOT DO. Terminal names, type compatibility, wire topology, cycles and
/// case completeness are all things only LabVIEW can know, and it checks them well. Reimplementing
/// them here would create a second source of truth that drifts - a failure mode this repository has
/// already met more than once. This is a pre-filter, never a replacement.
/// </summary>
internal static class AixmlCheck
{
    /// <summary>The sentinel: "I am referenced by nothing, number me yourself".</summary>
    private const string Sentinel = "0";

    /// <summary>
    /// LabVIEW's reserved panel-heap ceiling starts here and GROWS with the object count - measured
    /// at 42, 56, 67 for the first three objects of one VI, and up to 130 in a longer one. A uid
    /// below it makes LabVIEW log `trying to override with non-reserved UID`.
    /// </summary>
    private const int ObservedReservedFloor = 42;

    /// <summary>
    /// Where AIXML should start numbering to stay clear of that ceiling, and what this class's own
    /// repair pass raises a low uid to.
    ///
    /// A hundred times the observed floor: far enough above the highest ceiling ever measured
    /// (130) that no plausible object count reaches it, and low enough to stay readable.
    ///
    /// EXPOSED SO THE GENERATORS CAN USE IT RATHER THAN BE REPAIRED BY IT. Measured 2026-09-07 as
    /// a controlled pair - one socket VI converted twice, identical but for four uid numbers:
    /// uids 10..13 cost four `trying to override with non-reserved UID` warnings, uids 4200..4230
    /// cost none. The suite runner was having three uids raised on every single build, reported as
    /// three routine repairs; numbering at source makes that a no-op.
    /// </summary>
    internal const int SafeUidBase = ObservedReservedFloor * 100;

    internal enum Severity { Error, Warning, Info }

    /// <summary>An element with no outputs whose referenced terminal repeats (AixmlShorthand).</summary>
    internal const string OutputsNotDerivable = "outputsNotDerivable";

    internal sealed record Finding(Severity Severity, string Code, string Message, string? Uid = null)
    {
        internal JsonObject ToJson() => new()
        {
            ["severity"] = Severity.ToString().ToLowerInvariant(),
            ["code"] = Code,
            ["uid"] = Uid,
            ["message"] = Message,
        };
    }

    /// <summary>
    /// What the document is for, which decides the connector-pane FLAGS only - every other check
    /// runs alike.
    ///
    /// THE USER'S RULE OF 2026-10-31: every VI generated COMPLETELY NEW has at least one REQUIRED
    /// input - `error in` by default, else the most important input, chosen by its author - so a VI
    /// cannot be dropped on a diagram and forgotten: it has to be put into the data flow, or fed a
    /// constant where that is the logical implementation. A VI that is EXTENDED or REVISED keeps
    /// every flag exactly as it was, or code that already calls it stops running. Until that day
    /// the rule was the opposite - `error in` had to be `recommended`, and the repair below turned
    /// a `required` one back, an existing VI's included.
    /// </summary>
    internal enum PanePolicy
    {
        /// <summary>
        /// Authored by a tool for its own use or as a step of a longer route - a helper, a carrier,
        /// a class method on its way into the class (whose class input is already the required
        /// one). Outputs are kept off `required`; the inputs are the author's.
        /// </summary>
        Authored,

        /// <summary>A deliverable VI generated completely new: one input must be required.</summary>
        NewVi,

        /// <summary>A VI that already exists, regenerated to extend or revise it: no flag is touched.</summary>
        KeepAsIs,
    }

    /// <summary>
    /// Checks one AIXML document. <paramref name="xml"/> is the file's text; nothing is read from
    /// disk here so the whole check is unit-testable and costs no LabVIEW time.
    /// </summary>
    internal static List<Finding> Check(string xml, PanePolicy policy = PanePolicy.Authored)
    {
        var findings = new List<Finding>();

        // WHAT THE AUTHOR LEFT OUT IS WRITTEN BACK FIRST (AixmlShorthand): uid_parent from the
        // nesting, self-named outputs from the references. Every rule below sees the full document.
        var shorthand = AixmlShorthand.Expand(xml);
        xml = shorthand.Xml;
        foreach (var message in shorthand.NotDerived)
            findings.Add(new Finding(Severity.Error, OutputsNotDerivable, message));

        XElement root;
        try
        {
            root = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException failure)
        {
            // Worth catching here rather than leaving to LabVIEW: its parse failure arrives as
            // `Error -2628 ... An error occurred while parsing the document`, which reads like an
            // AIXML problem rather than a broken quote or a stray ampersand.
            findings.Add(new Finding(Severity.Error, "notWellFormedXml",
                $"The file is not well-formed XML: {failure.Message}"));
            return findings;
        }

        if (root.Name.LocalName != "VI")
            findings.Add(new Finding(Severity.Error, "rootIsNotVI",
                $"The root element is <{root.Name.LocalName}>; AIXML's root is always <VI>."));

        var elements = root.DescendantsAndSelf()
                           .Where(e => (string?)e.Attribute("uid") is { Length: > 0 })
                           .ToList();

        CheckDuplicateUids(root, elements, findings);
        CheckParents(root, elements, findings);
        CheckNesting(root, findings);
        CheckRings(root, findings);
        CheckEnums(root, findings);
        CheckTerminalWireRules(root, findings, policy);
        CheckIndicatorValues(root, findings);
        CheckNestedArrays(root, findings);
        CheckWireEndsHaveUids(root, findings);
        CheckTunnelIds(root, findings);
        CheckNetAttributes(root, findings);
        CheckTimestampValues(root, findings);
        CheckQuotedStrings(root, findings);
        CheckEventTimeoutInput(root, findings);
        CheckCommentLength(root, findings);
        CheckControlReadBeforeWait(root, findings);
        CheckStopModuleNotLast(root, findings);
        CheckWebBrowserReference(root, findings);
        CheckXNodeWrittenAsNode(root, findings);
        CheckNewViObjectStyleOrPath(root, findings);
        CheckExecTrailer(xml, findings);
        CheckWindowTrailer(xml, findings);
        CheckFrontPanelState(root, findings);
        CheckLook(root, findings);
        CheckPrimitiveForConstant(root, findings);
        CheckErrorStatusUnbundled(root, findings);
        CheckReservedRange(elements, findings);
        CheckMalleableName(root, findings);
        CheckViServerNames(root, findings);
        CheckClassPropertyNode(root, findings);
        CheckPrimitiveTerminalNames(root, findings);
        CheckClassOutputNotDynamic(root, findings);

        return findings;
    }

    internal const string ClassOutputNotDynamic = "classOutputNotDynamic";
    internal const string NewViObjectWithoutStyleOrPath = "newViObjectWithoutStyleOrPath";

    /// <summary>
    /// A class OUTPUT on the pane of a dynamic-dispatch method that is not <c>connection="dynamic"</c>
    /// while the input of the same class is. Every VI of a method must have the same pane, flags
    /// included, and LabVIEW's own methods, overrides and NI's providers write the class out as a
    /// dynamic-dispatch output. Composed with <c>recommended</c>, an override of an interface method
    /// came out "This VI does not match other VIs in the method; connector pane terminal(s) are
    /// different" - which names neither the terminal nor the flag (second branch acceptance,
    /// 2026-12-07, G1). Nothing caught it before the load.
    /// </summary>
    private static void CheckClassOutputNotDynamic(XElement root, List<Finding> findings)
    {
        static bool IsClass(XElement e) =>
            ((string?)e.Attribute("type"))?.Replace(" ", "", StringComparison.Ordinal) == "ref{UDClassInst}";
        static string ClassOf(XElement e)
        {
            var c = ((string?)e.Attribute("class") ?? "").Replace("\\5C", "\\", StringComparison.Ordinal)
                .Replace("\\3A", ":", StringComparison.Ordinal);
            c = c[(Math.Max(c.LastIndexOf('\\'), c.LastIndexOf('/')) + 1)..];
            return c[(c.LastIndexOf(':') + 1)..].ToLowerInvariant();
        }
        var dispatched = root.Descendants().Where(e => e.Name.LocalName == "Control" && IsClass(e)
                && (string?)e.Attribute("connection") == "dynamic"
                && (string?)e.Attribute("conIdx") is { Length: > 0 })
            .Select(ClassOf).ToHashSet();
        if (dispatched.Count == 0) return;
        foreach (var output in root.Descendants().Where(e => e.Name.LocalName == "Indicator" && IsClass(e)
                     && (string?)e.Attribute("conIdx") is { Length: > 0 }
                     && (string?)e.Attribute("connection") != "dynamic"))
        {
            var cls = ClassOf(output);
            if (!dispatched.Contains(cls) && !(cls.Length == 0 || dispatched.Contains(""))) continue;
            var name = (string?)output.Attribute("_name") ?? "Indicator";
            findings.Add(new Finding(Severity.Warning, ClassOutputNotDynamic,
                $"Output \"{name}\" carries the class of a dynamic-dispatch input but is "
                + $"connection=\"{(string?)output.Attribute("connection") ?? ""}\", not \"dynamic\". Every VI "
                + "of a method must have the same pane, flags included; the parent and NI's providers "
                + "write the class output as dynamic, so an override composed this way loads as "
                + "\"This VI does not match other VIs in the method\". Write connection=\"dynamic\".",
                (string?)output.Attribute("uid")));
        }
    }

    /// <summary>
    /// A WIRED terminal of a primitive <c>Node</c> that is a slip of a name the composer's tables
    /// know - <c>.not. x</c> for Not's <c>.not. x?</c> (field report, 2026-11-14: the check passed
    /// it, the composer refused it, one round trip). Only the same name with <c>?</c>, <c>.</c>,
    /// brackets, spaces or case changed is reported: the tables are harvested and incomplete.
    /// Measured over 1 500 cached NI exports (scripts/aixml_lint.py, the same rule): 0 findings;
    /// an edit-distance rule fired 7 times, each a REAL terminal the tables lack.
    /// </summary>
    private static void CheckPrimitiveTerminalNames(XElement root, List<Finding> findings)
    {
        foreach (var node in root.Descendants("Node"))
        {
            if (node.Attribute("type") is not null) continue;
            if ((string?)node.Attribute("_name") is not { } name
                || PrimitiveTerminalNames.Of(UnescapeAixml(name)) is not { } known) continue;
            foreach (var attribute in new[] { "inputs", "outputs" })
            {
                foreach (var entry in (((string?)node.Attribute(attribute)) ?? "").Split(','))
                {
                    var colon = entry.LastIndexOf(':');
                    if (colon <= 0 || entry[(colon + 1)..].Trim().Length == 0) continue;
                    var term = UnescapeAixml(entry[..colon]);
                    if (term.StartsWith("?parm", StringComparison.Ordinal)
                        || known.Any(k => string.Equals(k, term, StringComparison.OrdinalIgnoreCase))) continue;
                    var near = known.Where(k => PrimitiveTerminalNames.Squash(k) == PrimitiveTerminalNames.Squash(term))
                                    .Order(StringComparer.Ordinal).FirstOrDefault();
                    if (near is null) continue;
                    findings.Add(new Finding(Severity.Warning, "primitiveTerminalNearMiss",
                        $"\"{term}\" is not a terminal of {UnescapeAixml(name)}; did you mean \"{near}\"? "
                        + $"Terminal names are literal (known: {string.Join(", ", known.Order(StringComparer.Ordinal))}). "
                        + "The composer refuses the node.",
                        (string?)node.Attribute("uid")));
                }
            }
        }
    }

    /// <summary>The composer's CLASS_PROP_TYPE: an author's `{Auto.lvclass}`, library-qualified or not.</summary>
    private static readonly System.Text.RegularExpressions.Regex NamedClassNodeType = new(
        @"^\{\s*((?:[^{}:]+\.lvlib:)*[^{}:]+\.lvclass)\s*\}$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// A node type on a LabVIEW CLASS wire: NI's export spelling <c>{UDClassInst}</c>, or the class
    /// named by the author, <c>{Auto.lvclass}</c> / <c>{Lib.lvlib:Auto.lvclass}</c> (upstream #153,
    /// which the composer reads too). The named spelling drew a false <c>viServerClassUnknown</c>
    /// until 2026-11-25.
    /// </summary>
    internal static bool IsClassNodeType(string type) => ClassNodeName(type) is not null;

    /// <summary>"" for <c>{UDClassInst}</c>, the class name for the named spelling, null otherwise.</summary>
    private static string? ClassNodeName(string type)
    {
        if (type.Replace(" ", "") == "{UDClassInst}") return "";
        var m = NamedClassNodeType.Match(UnescapeAixml(type).Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// A Property Node on a LabVIEW CLASS - <c>type="{UDClassInst}"</c>, NI's export spelling (17 of
    /// NI's DQMH examples, `Module ID`), or <c>type="{Auto.lvclass}"</c>, which names the class. The pylabview composer, the default backend, composes it
    /// for LabVIEW 2026 since upstream #154 (2026-11-24) and refuses it for an older LabVIEW (not
    /// measured there); it refused it everywhere until then. Each field IS one accessor call, so the
    /// route for an older LabVIEW is a <c>Call</c> of the accessor
    /// per field with the class and error wires chained through. A WARNING: NI's converter on grpc
    /// was never measured on it.
    /// </summary>
    /// <summary>
    /// The LabVIEW release the composer writes for, read once per check; a test sets it. A class
    /// property node warned on LabVIEW 2026 too, where it composes - noise in every build that used
    /// one (the week test of 2026-11-30, four warnings on a VI that ran right). INFO there now.
    /// </summary>
    internal static Func<int?> ReleaseInUse { get; set; } = AixmlBackend.LabViewInUse;

    private static void CheckClassPropertyNode(XElement root, List<Finding> findings)
    {
        int? release = null;
        var releaseRead = false;
        foreach (var node in root.Descendants("Node"))
        {
            if ((string?)node.Attribute("_name") != "Property Node") continue;
            if ((string?)node.Attribute("type") is not { } type || ClassNodeName(type) is not { } named) continue;
            var cls = named.Length > 0 ? named : "<Class>.lvclass";
            var calls = (((string?)node.Attribute("fields")) ?? "").Split(',')
                .Select(f => f.Split('+', 2))
                .Where(p => p.Length == 2 && p[1].Trim().Length > 0)
                .Select(p => $"`{cls}:{(p[0].Trim() == "write" ? "Write" : "Read")} {UnescapeAixml(p[1].Trim())}.vi`")
                .ToList();
            if (!releaseRead) { release = ReleaseInUse(); releaseRead = true; }
            var composes = release >= 2026;
            findings.Add(new Finding(composes ? Severity.Info : Severity.Warning, "classPropertyNodeNotComposable",
                $"A Property Node on a LabVIEW class ({UnescapeAixml(type).Trim()}) is composed by the "
                + "composer for LabVIEW 2026 only, and refused for an older "
                + "LabVIEW. There, call the class's accessor instead, one Call per field"
                + (calls.Count > 0 ? $" ({string.Join(", ", calls)} by NI's default naming)" : "")
                + ", with the class wire and the error wire chained through them; "
                + "lvai_describe_class lists the accessors the class really has."
                + (composes ? $" LabVIEW {release} is in use here, so it composes - nothing to change." : ""),
                (string?)node.Attribute("uid")));
        }
    }

    /// <summary>The finding that KILLS LabVIEW inside ConvertAIXMLToVI; the RPC tools refuse it.</summary>
    internal const string CrashingPropertyName = "propertyNameUnknown";

    /// <summary>A name LabVIEW shows as a setting but no Property Node offers (issue #237).</summary>
    internal const string NotAViServerProperty = "notAViServerProperty";

    /// <summary>A sub-object's property written bare on its owner: `Plot Name` for `Plot.Plot Name`.</summary>
    internal const string SubObjectPropertyName = "propertyOnSubObject";

    /// <summary>
    /// Property Node fields and Invoke Node targets whose names no source knows.
    ///
    /// MEASURED 2026-10-10 on LabVIEW 2026 32-bit: <c>fields="read+Version Number"</c> on
    /// <c>{LV.Application}</c> KILLED LabVIEW inside ConvertAIXMLToVI, 4 of 4 runs - reference wired
    /// and unwired, uids spaced or not, net names with and without spaces. The log said
    /// <c>Insanity detected in heap BDHP ... {id } (0x4)</c>, then <c>DAbort ... Fatal insanities
    /// (0x00000004) exist in ReportInsanities</c> (fpsane.cpp). The real name is
    /// <c>Application:Version Number</c>, and with it the same document converted, errorCode 0,
    /// execState 1. So a property name with its CATEGORY dropped is not an error message waiting to
    /// happen - it is a lost LabVIEW session. Only that one class and that one shape were measured.
    ///
    /// SEVERITY FOLLOWS THE EVIDENCE. A name is known when the catalogue OR the names working AIXML
    /// uses (NI's exports, our helpers) contain it - see <see cref="ViServerVocabulary"/>, and the
    /// 2026-09-09 measurement there of what a catalogue-only check would have accused.
    /// - ERROR <c>propertyNameUnknown</c>: unknown, and a known name of the class is exactly
    ///   <c>Category:</c> + this name - the measured crash shape, and a fix that is certain.
    /// - WARNING <c>propertyNameNotKnown</c> / <c>methodNameNotKnown</c>: unknown and no such
    ///   match. Both lists are incomplete, so this is "verify by exporting a VI that uses it",
    ///   not a verdict; the nearest known name is offered when one is close.
    /// - WARNING <c>viServerClassUnknown</c>: an <c>{LV.*}</c> type that is not one of LabVIEW's
    ///   296 classes. A class with no known names at all is not judged.
    /// A nested property written with a dot (<c>Label.Text</c>) is accepted when its head is a
    /// known property: measured 2026-09-09, that is the working form (scripts/aixml_lint.py).
    /// </summary>
    private static void CheckViServerNames(XElement root, List<Finding> findings)
    {
        if (!ViServerVocabulary.Loaded) return;
        foreach (var node in root.Descendants("Node"))
        {
            var kind = (string?)node.Attribute("_name");
            if (kind is not ("Property Node" or "Invoke Node")) continue;
            if ((string?)node.Attribute("type") is not { Length: > 2 } cls || !cls.StartsWith('{')) continue;
            // a node on a LabVIEW CLASS names the class's own accessors - no list knows them
            // (CheckClassPropertyNode says what to do instead)
            if (IsClassNodeType(cls)) continue;
            var uid = (string?)node.Attribute("uid");

            if (!ViServerVocabulary.IsKnownClass(cls))
            {
                findings.Add(new Finding(Severity.Warning, "viServerClassUnknown",
                    $"{kind} type {cls} is not one of LabVIEW's VI Server classes "
                    + "(docs/vi-server-classes.tsv lists all 296). Check the spelling against "
                    + "lvai_vi_server_reference; for an invented class NI's ValidateAIXML (removed "
                    + "2026-12-21) answered `Invalid property ... the type of the source is void`.", uid));
                continue;
            }

            if (kind == "Property Node")
            {
                if (ViServerVocabulary.PropertiesOf(cls) is not { } known) continue;
                foreach (var field in ((string?)node.Attribute("fields") ?? "").Split(','))
                {
                    var plus = field.IndexOf('+');
                    if (plus < 0) continue;
                    var name = UnescapeAixml(field[(plus + 1)..]);
                    if (name.Length == 0 || known.Contains(name)) continue;
                    if (ViServerVocabulary.NotAProperty(cls, name) is { } why)
                    {
                        findings.Add(new Finding(Severity.Error, NotAViServerProperty,
                            $"\"{name}\" on {cls} is not a VI Server property, so no Property Node can "
                            + $"read or write it ({why.Replace("NOT a VI Server property: ", "")}). For a VI LabVIEW holds open, give each frame "
                            + "a value instead ({LV.Terminal} Create Constant on the inner terminal).", uid));
                        continue;
                    }
                    var dot = name.IndexOf('.');
                    if (dot > 0 && known.Contains(name[..dot])) continue;

                    var nested = ViServerVocabulary.NestedSpellings(cls, name);
                    if (nested.Count > 0)
                    {
                        findings.Add(new Finding(Severity.Warning, SubObjectPropertyName,
                            $"Property \"{name}\" is not {cls}'s own: it belongs to a sub-object and "
                            + "is written with the sub-object's property in front - "
                            + string.Join(" or ", nested.Select(n => $"\"{n}\" (written {EscapeColons(n)})"))
                            + ". The terminal carries the same dotted name. Measured 2026-11-20 on "
                            + "waveform graph, chart, XY and intensity graph: written that way it loads, "
                            + "and a write reads back. A plot's or cursor's field acts on the ACTIVE one: "
                            + "write `Active Plot` (or `Active Cursor`) first in the same node."
                            + (nested.Count == 1 ? " Fix repairs it." : " Several fit; name the one you mean."), uid));
                        continue;
                    }

                    var full = known.Where(k => k.EndsWith(":" + name, StringComparison.OrdinalIgnoreCase))
                                    .OrderBy(k => k.Length).ToList();
                    if (full.Count > 0)
                    {
                        // Several matches are several DIFFERENT properties - Version Number on
                        // {LV.Application} is both Application:… and Operating System:… - so all
                        // are named and none is chosen; Fix repairs only a single match.
                        var candidates = string.Join(" or ",
                            full.Select(k => $"\"{k}\" (written {EscapeColons(k)})"));
                        findings.Add(new Finding(Severity.Error, CrashingPropertyName,
                            $"Property \"{name}\" on {cls} is not a property name; "
                            + (full.Count == 1 ? $"{candidates} is" : $"{candidates} are")
                            + ". The short form was measured KILLING LabVIEW inside "
                            + "ConvertAIXMLToVI - `Fatal insanities ... in ReportInsanities`, 4 of "
                            + "4 runs for \"Version Number\" on {LV.Application} - so the "
                            + "conversion tools refuse this document. Write the full name"
                            + (full.Count == 1 ? "." : " of the one you mean."), uid));
                        continue;
                    }
                    var near = Nearest(name, known);
                    findings.Add(new Finding(Severity.Warning, "propertyNameNotKnown",
                        $"Property \"{name}\" on {cls} is in neither LabVIEW's catalogue nor any "
                        + "AIXML known to work"
                        + (near is null ? "" : $"; the nearest known name is \"{near}\"")
                        + ". Both lists are incomplete, so verify it: export a VI that uses the "
                        + "property and copy NI's spelling. An unknown property name was measured "
                        + "killing LabVIEW inside ConvertAIXMLToVI.", uid));
                }
            }
            else if ((string?)node.Attribute("target") is { Length: > 0 } target
                     && ViServerVocabulary.MethodsOf(cls) is { } methods)
            {
                var name = UnescapeAixml(target);
                if (methods.Contains(ViServerVocabulary.FoldMethod(name))) continue;
                var near = Nearest(ViServerVocabulary.FoldMethod(name), methods);
                findings.Add(new Finding(Severity.Warning, "methodNameNotKnown",
                    $"Method \"{name}\" on {cls} is in neither LabVIEW's catalogue nor any AIXML "
                    + "known to work"
                    + (near is null ? "" : $"; the nearest known name is \"{near}\"")
                    + ". NI's ValidateAIXML (removed 2026-12-21) answered `Invalid method` for an "
                    + "invented one; what the composer does with it is not measured.", uid));
            }
        }
    }

    /// <summary>
    /// The repair for <see cref="CrashingPropertyName"/>: a short property name whose ONE known
    /// <c>Category:Name</c> match leaves nothing to guess gets that name - in <c>fields</c> and in
    /// the node's own terminal list, where the property's terminal carries the same name. Two or
    /// more matches stay a reported error: picking one would be a guess.
    /// </summary>
    private static void RepairShortPropertyNames(XElement root, List<Repair> repairs)
    {
        if (!ViServerVocabulary.Loaded) return;
        foreach (var node in root.Descendants("Node"))
        {
            if ((string?)node.Attribute("_name") != "Property Node") continue;
            if ((string?)node.Attribute("type") is not { } cls
                || ViServerVocabulary.PropertiesOf(cls) is not { } known) continue;
            var fields = ((string?)node.Attribute("fields") ?? "").Split(',');
            var changed = false;
            for (var i = 0; i < fields.Length; i++)
            {
                var plus = fields[i].IndexOf('+');
                if (plus < 0) continue;
                var written = fields[i][(plus + 1)..];
                var name = UnescapeAixml(written);
                if (name.Length == 0 || known.Contains(name)) continue;
                var dot = name.IndexOf('.');
                if (dot > 0 && known.Contains(name[..dot])) continue;
                // a sub-object's property first (`Plot Name` on a graph is `Plot.Plot Name`), then
                // a dropped category - the order CheckViServerNames reports them in
                var nested = ViServerVocabulary.NestedSpellings(cls, name);
                var full = nested.Count > 0
                    ? nested.ToList()
                    : known.Where(k => k.EndsWith(":" + name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (full.Count != 1) continue;

                var replacement = EscapeColons(full[0]);
                fields[i] = fields[i][..(plus + 1)] + replacement;
                foreach (var attribute in new[] { "inputs", "outputs" })
                {
                    if ((string?)node.Attribute(attribute) is not { Length: > 0 } list) continue;
                    node.SetAttributeValue(attribute, string.Join(",", list.Split(',').Select(entry =>
                        entry.StartsWith(written + ":", StringComparison.Ordinal)
                            ? replacement + entry[written.Length..]
                            : entry)));
                }
                changed = true;
                repairs.Add(nested.Count > 0
                    ? new Repair(SubObjectPropertyName,
                        $"Property \"{name}\" on {cls} renamed to \"{full[0]}\" (in fields and in its "
                        + "terminal name): it is a property of the sub-object, written with the "
                        + "sub-object's property in front.",
                        (string?)node.Attribute("uid"))
                    : new Repair(CrashingPropertyName,
                        $"Property \"{name}\" on {cls} renamed to \"{full[0]}\" (in fields and in its "
                        + "terminal name). The short form was measured killing LabVIEW inside "
                        + "ConvertAIXMLToVI.",
                        (string?)node.Attribute("uid")));
            }
            if (changed) node.SetAttributeValue("fields", string.Join(",", fields));
        }
    }

    private static string UnescapeAixml(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\\([0-9A-Fa-f]{2})",
            m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    private static string EscapeColons(string name) => name.Replace(":", "\\3A", StringComparison.Ordinal);

    /// <summary>The closest known name by edit distance, when it is close enough to be a typo.</summary>
    private static string? Nearest(string name, IEnumerable<string> known)
    {
        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (var candidate in known)
        {
            if (Math.Abs(candidate.Length - name.Length) > bestDistance) continue;
            var d = EditDistance(name.ToLowerInvariant(), candidate.ToLowerInvariant());
            if (d < bestDistance) (best, bestDistance) = (candidate, d);
        }
        return best is not null && bestDistance <= Math.Max(2, name.Length / 3) ? best : null;
    }

    private static int EditDistance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                                      previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    /// <summary>
    /// An <c>&lt;Indicator&gt;</c> with no <c>value</c>. THIS LOSES THE WHOLE DOCUMENT, and until
    /// 2026-09-14 nothing cheap saw it.
    ///
    /// MEASURED on two interface-method documents in one cold build:
    /// <c>ConvertAIXMLToVI</c> answers <c>Error -2628, An error occurred while parsing the
    /// document</c> and writes NOTHING - <c>viBytes 0</c>. Adding <c>value</c> to each Indicator
    /// and changing nothing else converts clean, 6331 bytes. The file is well-formed XML with no
    /// BOM, so <c>-2628</c> here means a SCHEMA-required attribute is missing rather than that the
    /// XML is malformed, and both this checker and <c>scripts/aixml_lint.py</c> answered clean.
    ///
    /// AND THE STEP BEFORE IT POINTS ELSEWHERE, which is what made it expensive: inside
    /// <c>lvai_add_class_method</c> the preceding validate refusal was classified
    /// <c>classWireStrictness</c> - the documented case where NI's validator was stricter than the
    /// converter - and converted through on purpose (history: that classification was removed with
    /// NI's validator on 2026-12-21). So the real fault surfaced one step later wearing a parser's
    /// message, after a verdict had already said "this refusal is expected".
    ///
    /// SCOPED TO <c>Indicator</c> UNTIL 2026-09-15, AND THE SCOPE WAS WRONG. The failing documents
    /// happened to carry a <c>value</c> on every Control, so this said the Control case was
    /// untested and told readers to widen it only when someone probed it. Probed, with a control
    /// arm because a probe that detects nothing proves nothing - three one-element documents
    /// differing in nothing but the attribute:
    ///
    ///     Control  no value    Error -2628, 0 bytes      Control  value="0"   errorCode 0, 3968 bytes
    ///     Constant no value    Error -2628, 0 bytes
    ///
    /// So ALL THREE element kinds that carry <c>value</c> require it, and the narrow rule was
    /// letting two thirds of the fault through. Worth noting how the gap survived: the restriction
    /// was honest about what it had measured, which is right - what was missing is that nobody ran
    /// the three-minute probe that would have settled it.
    /// </summary>
    /// <summary>
    /// An array nested in an array, <c>array{array{double}}</c>: LabVIEW has no such type. A 2D
    /// array is <c>array.2{double}</c>. scripts/aixml_lint.py has refused it since 2026-09-09
    /// (<c>array-nested</c>); this check did not, and the two backends then failed differently on
    /// the same document, measured 2026-11-01 on a TDMS read-back of the tank-monitor cold build:
    /// NI's converter answered `Error 53, Manager call not supported` and wrote nothing, while the
    /// pylabview composer WROTE an eBad VI ("source string, sink 1D array of string" on `TDMS Read`
    /// `channel name(s) out`, and "Polymorphic terminal cannot accept this data type"). With
    /// `array.2{...}` the same document is executable on both and reads the file back correctly.
    /// </summary>
    private static void CheckNestedArrays(XElement root, List<Finding> findings)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Attribute("type")?.Value is not { } type ||
                !type.Replace(" ", "").Contains("array{array{", StringComparison.Ordinal))
                continue;
            var name = element.Attribute("_name")?.Value ?? element.Name.LocalName;
            findings.Add(new Finding(Severity.Error, "arrayNested",
                $"{element.Name.LocalName} \"{name}\" has type=\"{type}\": an array nested in an " +
                "array, which LabVIEW does not have. A multidimensional array is written " +
                "array.N{...} - array.2{double} for 2D. The composer writes a BROKEN VI for the " +
                "nested form.",
                (string?)element.Attribute("uid")));
        }
    }

    /// <summary>
    /// An element that carries `inputs` or `outputs` - a wire end - with no `uid`. A net is named
    /// `uid.terminal`, so such an element cannot be wired at all. Measured 2026-11-01 on a For Loop
    /// `&lt;Tunnel&gt;` written without `uid`/`uid_parent`, as several prose examples in the
    /// reference showed it: NI's converter refused the document (`Error -2628`, nothing written)
    /// and the composer said "ends at in None of Tunnel, which is not composable yet", which the
    /// pump-station cold build's Caraya agent read as a composer gap.
    /// </summary>
    private static void CheckWireEndsHaveUids(XElement root, List<Finding> findings)
    {
        foreach (var element in root.Descendants())
        {
            if ((string?)element.Attribute("uid") is { Length: > 0 }) continue;
            var name = element.Attribute("_name")?.Value ?? element.Attribute("_id")?.Value ?? "";
            if (element.Attribute("inputs") is null && element.Attribute("outputs") is null)
            {
                // A structure, frame or shift register: what is nested in it names it as uid_parent.
                // ATM run 42 (2026-12-25): a <ShiftReg> without one ended the composer in a bare
                // StopIteration; a loop, frame or Event Structure without one was refused with a
                // message about a NET that crosses a boundary or has no source.
                if (element.HasElements)
                    findings.Add(new Finding(Severity.Error, "containerWithoutUid",
                        $"<{element.Name.LocalName}{(name.Length > 0 ? $" {name}" : "")}> has no uid, and " +
                        $"{element.Elements().Count()} element(s) are nested in it (first " +
                        $"<{element.Elements().First().Name.LocalName}>). They name it as uid_parent: give it a uid."));
                continue;
            }
            findings.Add(new Finding(Severity.Error, "wireEndWithoutUid",
                $"<{element.Name.LocalName}{(name.Length > 0 ? $" {name}" : "")}> carries inputs or " +
                "outputs and has no uid. A net is named uid.terminal, so nothing can wire to it: " +
                "give it uid (and uid_parent - its structure's uid, or root). The composer refuses " +
                "it with a message that does not name the missing uid."));
        }
    }

    private static readonly System.Text.RegularExpressions.Regex TunnelId =
        new(@"^(In|Out|Local)[1-9][0-9]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// A Tunnel's <c>_id</c> IS its direction: NI's schema allows only <c>(In|Out)[1-9][0-9]*</c>
    /// (stacked-sequence locals add <c>LocalN</c>), and the composer reads an <c>In</c> prefix as
    /// input and anything else as output. A CLD benchmark build (2026-11-18) wrote
    /// <c>_id="iFD"</c> and <c>"oB"</c>; the composer took both as outputs and failed with
    /// "case tunnel iFD: no typed wire reaches it", a regeneration cycle later. aixml2vi.py's
    /// <c>refuse_bad_tunnel_ids</c> and scripts/aixml_lint.py's <c>tunnel-id</c> say the same.
    /// </summary>
    private static void CheckTunnelIds(XElement root, List<Finding> findings)
    {
        foreach (var tunnel in root.Descendants("Tunnel"))
        {
            var id = (string?)tunnel.Attribute("_id") ?? "";
            if (TunnelId.IsMatch(id)) continue;
            findings.Add(new Finding(Severity.Error, "tunnelIdNotDirection",
                $"Tunnel _id=\"{id}\": a tunnel's _id must be In<n> (input) or Out<n> (output), n from 1 - " +
                "the prefix IS the direction. NI's schema refused anything else (Error -2628), and the " +
                "pylabview composer refuses it by name.",
                (string?)tunnel.Attribute("uid")));
        }
    }

    private static void CheckIndicatorValues(XElement root, List<Finding> findings)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            var kind = element.Name.LocalName;
            if (kind is not ("Indicator" or "Control" or "Constant")) continue;
            if (element.Attribute("value") is not null) continue;

            var name = element.Attribute("_name")?.Value ?? kind;
            var uid = (string?)element.Attribute("uid");
            var type = element.Attribute("type")?.Value;
            var literal = type is { Length: > 0 } ? Tools.TestTools.DefaultFor(type) : "";

            findings.Add(new Finding(Severity.Error, "indicatorWithoutValue",
                $"{kind} \"{name}\" has no `value` attribute, which AIXML's closed schema "
                + "requires: the WHOLE document is refused for it and nothing is written (measured "
                + "2026-09-14 on an Indicator and 2026-09-15 on a Control and a Constant, with NI's "
                + "converter, removed 2026-12-21). Write "
                + $"value=\"{literal}\"" + (type is { Length: > 0 } ? $" for type {type}." : ".")
                + (kind == "Constant"
                    ? " NOT repaired automatically, unlike an Indicator or a Control: on a "
                      + "constant the literal is the DATA rather than a default state, so writing "
                      + "the type default would convert cleanly and compute the wrong answer."
                    : ""),
                uid));
        }
    }

    /// <summary>
    /// The NET attribute a terminal or constant must carry: <c>outputs</c> on a
    /// <c>&lt;Control&gt;</c> or <c>&lt;Constant&gt;</c>, <c>inputs</c> on an
    /// <c>&lt;Indicator&gt;</c>. THE SAME <c>-2628</c> FAMILY AS THE MISSING <c>value</c>, one
    /// attribute over, and required EVEN WHEN THE TERMINAL IS UNWIRED.
    ///
    /// MEASURED as one-element documents differing in nothing but the attribute -
    /// <c>docs/cold-build-shakerrig.md</c> §2 for Control and Indicator,
    /// <c>docs/cold-build-conveyorrig.md</c> §2 widening it to Constant:
    ///
    ///     Control  no outputs   Error -2628, 0 bytes     Control  outputs=…   errorCode 0, 3792 bytes
    ///     Indicator no inputs   Error -2628, 0 bytes
    ///     Constant no outputs   Error -2628, 0 bytes     Constant outputs=…   errorCode 0, 3584 bytes
    ///
    /// AN UNWIRED TERMINAL IS THE NORMAL CASE, not an exotic one: an interface declaration passes
    /// its class wire and error cluster through and leaves the payload alone, so its own payload
    /// control and indicator are deliberately unwired. The spelling for that is the attribute
    /// present with an EMPTY net - <c>outputs="value:"</c> - measured on all three kinds in one
    /// document, 4 216 bytes, and accepted by <c>scripts/aixml_lint.py</c>'s terminal-list rule,
    /// which counts empty ENTRIES and sees one non-empty one here.
    ///
    /// WHY THIS IS IN A CHEAP CHECKER AT ALL, given that <c>ValidateAIXML</c> names it outright
    /// with a line and a column in 5-8 ms: because a real route converts WITHOUT validating.
    /// <c>lvai_add_class_method</c> does it on purpose - the validator is genuinely stricter for a
    /// class wire - and that is where the missing-<c>value</c> case cost a diagnosis. This costs
    /// 0.05 ms and no LabVIEW.
    /// </summary>
    private static void CheckNetAttributes(XElement root, List<Finding> findings)
    {
        // Every net any element mentions, so the repair can tell an unwired terminal from one whose
        // attribute is missing while something already reads its net. Both halves of a
        // `terminal:net` pair matter here only for the net, which is the part after the colon.
        var referenced = root.DescendantsAndSelf()
            .SelectMany(e => new[] { (string?)e.Attribute("inputs"), (string?)e.Attribute("outputs") })
            .Where(list => list is { Length: > 0 })
            .SelectMany(list => list!.Split(','))
            .Select(entry => entry.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[1].Length > 0)
            .Select(parts => parts[1])
            .ToHashSet(StringComparer.Ordinal);

        foreach (var element in root.DescendantsAndSelf())
        {
            var kind = element.Name.LocalName;
            var attribute = kind switch
            {
                "Control" or "Constant" => "outputs",
                "Indicator" => "inputs",
                _ => null,
            };
            if (attribute is null || element.Attribute(attribute) is not null) continue;

            var name = element.Attribute("_name")?.Value ?? kind;
            var uid = (string?)element.Attribute("uid");
            var nets = uid is { Length: > 0 }
                ? referenced.Where(net => net.StartsWith(uid + ".", StringComparison.Ordinal))
                            .Distinct(StringComparer.Ordinal).ToList()
                : [];

            var spelling = nets.Count switch
            {
                0 => $"{attribute}=\"value:\"",
                1 => $"{attribute}=\"value:{nets[0]}\"",
                _ => $"{attribute}=\"value:<one of {string.Join(", ", nets)}>\"",
            };

            findings.Add(new Finding(Severity.Error, "terminalWithoutNetAttribute",
                $"{kind} \"{name}\" has no `{attribute}` attribute, which AIXML's closed schema "
                + "requires: the WHOLE document is refused for it and nothing is written, even when "
                + "the terminal is deliberately unwired. "
                + $"Write {spelling}"
                + (nets.Count == 0
                    ? " - the attribute must be there, the net behind it need not."
                    : nets.Count == 1
                        ? $", because \"{nets[0]}\" is already read elsewhere in this document."
                        : " - several nets in this document name this uid, so which one belongs "
                          + "here is the author's call and nothing is repaired."),
                uid));
        }
    }

    /// <summary>
    /// Two elements sharing a uid. NOT caught by LabVIEW, which silently renumbers one of them -
    /// measured: a file written with 9010 / 9020 / 9010 came back as 9045 / 9020 / 9010.
    ///
    /// A WARNING when nothing is nested inside the uid, because nothing breaks: the VI generated and
    /// ran, and Fix renumbers it. What you lose is the correspondence between the file you wrote and
    /// the file you get back. <c>uid="0"</c> is exempt: it asks for no number at all and was
    /// measured reusable.
    ///
    /// AN ERROR (<c>duplicateParentUid</c>) when some element names the uid as its uid_parent: which
    /// twin is the parent cannot be told, Fix leaves it alone, and the pylabview composer resolved
    /// uid_parent through a map that keeps the LAST twin - so the children landed in the later
    /// structure. Session-7 report M9, 2026-11-03: a new loop reused a later Case Structure's uids,
    /// composed with only this warning, and the VI failed elsewhere. The composer refuses it now too.
    /// </summary>
    private static void CheckDuplicateUids(XElement root, List<XElement> elements, List<Finding> findings)
    {
        var duplicates = elements
            .Select(e => (string)e.Attribute("uid")!)
            .Where(uid => uid != Sentinel)
            .GroupBy(uid => uid, StringComparer.Ordinal)
            .Where(group => group.Count() > 1);
        var parents = root.DescendantsAndSelf()
            .Select(e => (string?)e.Attribute("uid_parent"))
            .Where(p => p is { Length: > 0 })
            .ToHashSet(StringComparer.Ordinal);

        foreach (var group in duplicates)
            findings.Add(parents.Contains(group.Key)
                ? new Finding(Severity.Error, DuplicateParentUid,
                    $"uid \"{group.Key}\" is used by {group.Count()} elements AND something is nested " +
                    "inside it (a uid_parent names it), so which of them is the parent cannot be " +
                    "told: LabVIEW renumbers one in silence, and the pylabview composer puts the " +
                    "children into the LAST one. Give each element its own uid.", group.Key)
                : new Finding(Severity.Warning, "duplicateUid",
                    $"uid \"{group.Key}\" is used by {group.Count()} elements. LabVIEW accepts this and "
                    + "silently renumbers one of them, so the export will not match this file. "
                    + "Only uid=\"0\" may legally repeat.", group.Key));
    }

    /// <summary>A shared uid something is nested inside - an error, see CheckDuplicateUids.</summary>
    internal const string DuplicateParentUid = "duplicateParentUid";

    /// <summary>
    /// A <c>uid_parent</c> naming no element. THE ONE THAT SILENTLY CHANGES THE DIAGRAM - see the
    /// class summary. An error, not a warning.
    /// </summary>
    private static void CheckParents(XElement root, List<XElement> elements, List<Finding> findings)
    {
        var known = new HashSet<string>(
            elements.Select(e => (string)e.Attribute("uid")!), StringComparer.Ordinal);

        foreach (var element in root.DescendantsAndSelf())
        {
            if ((string?)element.Attribute("uid_parent") is not { Length: > 0 } parent) continue;
            if (parent is "root" || known.Contains(parent)) continue;

            findings.Add(new Finding(Severity.Error, "danglingParent",
                $"<{element.Name.LocalName}> has uid_parent=\"{parent}\", which matches no element. "
                + "LabVIEW does NOT reject this: it places the element on the TOP-LEVEL diagram and "
                + "reports nothing. Measured - an element meant to sit inside a structure ends up "
                + "outside it, changing what the diagram does.",
                (string?)element.Attribute("uid")));
        }
    }

    /// <summary>
    /// An element written INSIDE a container - a <c>&lt;Structure&gt;</c>, a <c>&lt;CaseFrame&gt;</c>,
    /// a <c>&lt;ShiftReg&gt;</c> - whose <c>uid_parent</c> names something else. THE XML NESTING
    /// WINS, so the element lands inside the container whatever <c>uid_parent</c> says.
    ///
    /// FOUND on the fourth ATM cold build, 2026-09-25: three shift-register seed constants written
    /// inside the consumer loop's <c>&lt;Structure&gt;</c> with <c>uid_parent="root"</c> landed
    /// INSIDE the loop, turned the seeds into feedback, and left <c>ATM Main.vi</c> eBad. MEASURED
    /// the same day as a clean A/B, one While Loop and one seed constant feeding its shift register,
    /// the two documents differing only in where the constant is written: nested, ValidateAIXML
    /// answers <c>While Loop: Is a member of a cycle</c>; at document top level, errorCode 0 and a
    /// 6 954-byte VI. It is the converse of the FreeLabel case CLAUDE.md records, where the same
    /// <c>uid_parent</c> at top level does NOT reach the loop - in both, the nesting decides.
    ///
    /// NOT REPAIRED: the author wrote one intent into the nesting and another into the attribute,
    /// and which one was meant is not in the document.
    /// </summary>
    private static void CheckNesting(XElement root, List<Finding> findings)
    {
        foreach (var element in root.Descendants())
        {
            if ((string?)element.Attribute("uid_parent") is not { Length: > 0 } parent) continue;
            if (element.Parent is not { } container || container == root) continue;
            if ((string?)container.Attribute("uid") is not { Length: > 0 } containerUid) continue;
            if (parent == containerUid) continue;

            findings.Add(new Finding(Severity.Error, "uidParentContradictsNesting",
                $"<{element.Name.LocalName}> is written inside <{container.Name.LocalName}> "
                + $"uid=\"{containerUid}\" but says uid_parent=\"{parent}\". LabVIEW follows the "
                + "NESTING, not the attribute - measured 2026-09-25: a seed constant nested in a "
                + "While Loop with uid_parent=\"root\" landed inside the loop and made the diagram a "
                + "cycle. Move the element to where uid_parent says it belongs (document top level "
                + "for root), or change uid_parent to the container's uid.",
                (string?)element.Attribute("uid")));
        }
    }

    /// <summary>
    /// A Ring whose default <c>value</c> is not among its <c>values</c>. Not caught by LabVIEW -
    /// measured with value="7" against values="[0,1]", errorCode 0.
    /// </summary>
    private static void CheckRings(XElement root, List<Finding> findings)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            if ((string?)element.Attribute("values") is not { Length: > 0 } values) continue;
            if ((string?)element.Attribute("value") is not { Length: > 0 } value) continue;

            var allowed = values.Trim('[', ']')
                                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                                .Select(v => v.Trim())
                                .ToList();
            if (allowed.Count == 0 || allowed.Contains(value.Trim(), StringComparer.Ordinal)) continue;

            findings.Add(new Finding(Severity.Warning, "ringValueNotInValues",
                $"\"{element.Attribute("_name")?.Value ?? element.Name.LocalName}\" has value="
                + $"\"{value}\" which is not among values=\"{values}\". LabVIEW accepts this "
                + "without complaint.", (string?)element.Attribute("uid")));
        }
    }

    /// <summary>
    /// An enum whose <c>value</c> is one of its LABELS instead of the label's index, and an index
    /// past the end of the list. MEASURED 2026-09-04 by generating one probe VI and exporting it
    /// back, on a five-item enum:
    ///
    /// <code>
    ///   authored value="1"                 -> exported 1   correct
    ///   authored value="open or create"    -> exported 0   the label is DISCARDED
    ///   authored value="9"                 -> exported 4   CLAMPED to the last item
    /// </code>
    ///
    /// <c>ValidateAIXML</c> answered <c>errorCode 0</c> for all three. Neither fault is visible
    /// anywhere downstream: the VI generates, compiles and runs, with the wrong constant.
    ///
    /// What it cost in the field: a <c>TDMS Open</c> authored as <c>value="open or create"</c> ran
    /// as "open", so the write failed on a file that did not exist yet - and the symptom was
    /// <c>Error 7, file not found</c>, which points at the PATH. 2.5 minutes to find on a diagram
    /// of nine nodes.
    ///
    /// THE LABEL CASE IS REPAIRED, the out-of-range one is not: an index the author typed is a
    /// number they meant, and clamping it here would only hide what LabVIEW already does silently.
    /// Same line the Ring check draws, for the same reason.
    /// </summary>
    private static void CheckEnums(XElement root, List<Finding> findings)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            // A Ring lists its labels in `items`/`values` beside a plain `type`, and CheckRings
            // owns that shape. An enum carries them INSIDE the type, which is the only case here.
            if (element.Attribute("values") is not null) continue;
            if (EnumLabels(element) is not { Count: > 0 } labels) continue;
            if ((string?)element.Attribute("value") is not { Length: > 0 } value) continue;

            var name = element.Attribute("_name")?.Value ?? element.Name.LocalName;
            var uid = (string?)element.Attribute("uid");

            if (int.TryParse(value, out var index))
            {
                // A NUMBER IS ALWAYS AN INDEX, even where a label happens to look like one -
                // `uint16{0,1,2}` is legal, and guessing "they meant the label" would break the
                // ordinary case to rescue an exotic one.
                if (index >= 0 && index < labels.Count) continue;

                findings.Add(new Finding(Severity.Warning, "enumValueOutOfRange",
                    $"\"{name}\" has value=\"{value}\" but its type lists {labels.Count} item(s), "
                    + $"so the valid range is 0..{labels.Count - 1}. LabVIEW accepts this and CLAMPS "
                    + "it - measured: 9 became 4 on a five-item enum, with errorCode 0. Not repaired "
                    + "here, because which item you meant is not knowable.", uid));
                continue;
            }

            var match = labels.IndexOf(value);
            findings.Add(new Finding(Severity.Warning, "enumValueIsALabel",
                match >= 0
                    ? $"\"{name}\" has value=\"{value}\", which is the LABEL of item {match}, not "
                      + $"an index. LabVIEW discards it and writes 0 (measured on NI's converter, "
                      + $"removed 2026-12-21). Write value=\"{match}\"."
                    : $"\"{name}\" has value=\"{value}\", which is neither an index nor one of its "
                      + $"item labels ({string.Join(", ", labels)}). LabVIEW writes 0. Not repaired "
                      + "here: nothing says which item was meant.", uid));
        }
    }

    /// <summary>
    /// The item labels of an enum <c>type</c> - <c>uint8{Label A,Label B}</c>, §5 of
    /// aixml-reference.md. Null for anything else.
    ///
    /// THE SPLIT IS ON COMMAS AND A LABEL CONTAINING ONE IS INDISTINGUISHABLE. That is a property
    /// of the format rather than of this parser, and it degrades safely: such a label simply fails
    /// to match, which produces the un-repairable warning instead of a wrong repair.
    /// </summary>
    private static List<string>? EnumLabels(XElement element)
    {
        if ((string?)element.Attribute("type") is not { Length: > 0 } type) return null;

        var open = type.IndexOf('{', StringComparison.Ordinal);
        if (open <= 0 || !type.EndsWith("}", StringComparison.Ordinal)) return null;

        var baseType = type[..open];
        if (!baseType.StartsWith("int", StringComparison.Ordinal)
            && !baseType.StartsWith("uint", StringComparison.Ordinal)) return null;

        var inner = type[(open + 1)..^1];
        return inner.Length == 0 ? null : [.. inner.Split(',')];
    }

    /// <summary>
    /// A <c>Control</c> or <c>Indicator</c> that is ON the connector pane and carries no
    /// <c>connection</c> attribute. MEASURED 2026-09-04 on a three-terminal probe: the omitted
    /// attribute does not mean "let LabVIEW decide", it means <b>required</b> - for an input and
    /// an output alike. `with attr` came back recommended, `no attr` and `out no attr` required.
    ///
    /// FOR AN OUTPUT THAT IS ALWAYS WRONG, and the damage lands somewhere else: NI's style guide
    /// has no required output, and LabVIEW enforces the flag at the CALL SITE, so every caller
    /// that leaves the terminal unwired is not executable - `Error 1003`. The VI itself looks
    /// perfect. Found the hard way on a generated class method whose `data` output was required:
    /// a whole Caraya suite answered `7101, At least one test is not in a executable state`, and
    /// AIXML validation, ConvertAIXMLToVI, the subVI swap and LabVIEW's own export had all passed.
    ///
    /// FOR AN INPUT it is merely a choice made by accident, so this is Info rather than Warning:
    /// a required input is legitimate, and only the author knows whether it was meant.
    /// </summary>
    private static void CheckTerminalWireRules(XElement root, List<Finding> findings, PanePolicy policy)
    {
        if (policy == PanePolicy.NewVi) CheckRequiredInput(root, findings);
        foreach (var element in root.DescendantsAndSelf())
        {
            var kind = element.Name.LocalName;
            if (kind is not ("Control" or "Indicator")) continue;

            // No conIdx, no terminal: `connection` without one is dropped on export anyway, so an
            // off-pane control has no wire rule to get wrong.
            if ((string?)element.Attribute("conIdx") is not { Length: > 0 }) continue;

            var name = element.Attribute("_name")?.Value ?? kind;
            var uid = (string?)element.Attribute("uid");
            var connection = (string?)element.Attribute("connection");

            if (connection is not { Length: > 0 })
            {
                if (kind == "Indicator")
                    findings.Add(new Finding(Severity.Warning, "outputTerminalDefaultsToRequired",
                        $"Output \"{name}\" is on the connector pane with no `connection`, which "
                        + "LabVIEW reads as REQUIRED. An output must never be required: every caller "
                        + "that leaves it unwired becomes non-executable (Error 1003), and nothing "
                        + "reports it in THIS VI. Write connection=\"recommended\".", uid));
                else
                    findings.Add(new Finding(Severity.Info, "inputTerminalDefaultsToRequired",
                        $"Input \"{name}\" is on the connector pane with no `connection`, which "
                        + "LabVIEW reads as REQUIRED - not as \"unspecified\". Say which you mean: "
                        + "`required`, `recommended` or `optional`. Left alone here because a "
                        + "required input is a legitimate choice.", uid));
                continue;
            }

            // THE ATTRIBUTE IS PRESENT AND CAN STILL BE WRONG, which is the half this check was
            // blind to until 2026-09-17. It returned early on any `connection`, so it caught only
            // the omitted case and waved through a flag that says the wrong thing outright.
            if (kind == "Indicator" && IsRequired(connection))
                findings.Add(new Finding(Severity.Warning, "outputTerminalIsRequired",
                    $"Output \"{name}\" is connection=\"required\". That is the same defect as "
                    + "omitting the attribute, only stated on purpose: LabVIEW enforces the flag "
                    + "at the CALL SITE, so every caller that leaves it unwired is Error 1003 "
                    + "while this VI compiles, runs and exports perfectly. Write "
                    + "\"recommended\".", uid));
            else if (policy == PanePolicy.NewVi && kind == "Control" && IsHouseErrorIn(name)
                     && !IsRequired(connection))
                findings.Add(new Finding(Severity.Warning, ErrorInNotRequired,
                    $"`error in` is connection=\"{connection}\", and it is KEPT as written. The house "
                    + "default for a VI generated completely new is REQUIRED (2026-10-31), so every "
                    + "caller has to put it into the error chain - no VI is dropped on a diagram and "
                    + "forgotten. Write required, or leave `connection` out, unless the caller asked "
                    + "for another flag. A VI that already exists: check it with newVi: false.", uid));
        }
    }

    internal const string ErrorInNotRequired = "errorInNotRequired";
    internal const string NoRequiredInput = "noRequiredInput";

    /// <summary>
    /// A NEW VI with inputs on its pane and none of them required. Only where there is no house
    /// `error in` - that one has its own finding. Without it the choice is the author's (the most
    /// important input), so this is never repaired: an input picked by position would be a guess. A
    /// WARNING since issue #294 (2026-12-24), an error that refused the VI before: every input here
    /// carries a `connection` its author wrote, and what is written stands. A VI with no input on its pane has nothing to
    /// require. An input with NO `connection` counts as required, because LabVIEW reads it so.
    /// </summary>
    private static void CheckRequiredInput(XElement root, List<Finding> findings)
    {
        var inputs = root.DescendantsAndSelf()
            .Where(e => e.Name.LocalName == "Control")
            .Where(e => (string?)e.Attribute("conIdx") is { Length: > 0 })
            .ToList();
        if (inputs.Count == 0) return;
        if (inputs.Any(e => IsHouseErrorIn(e.Attribute("_name")?.Value ?? ""))) return;
        if (inputs.Any(e => (string?)e.Attribute("connection") is not { Length: > 0 } c || IsRequired(c)))
            return;
        findings.Add(new Finding(Severity.Warning, NoRequiredInput,
            "This VI is generated completely new, has inputs on its connector pane and no `error in`, "
            + "and none of its inputs is connection=\"required\". The rule (the user's, 2026-10-31): "
            + "a new VI makes `error in` required, or - without one - its MOST IMPORTANT input, so it "
            + "has to be put into the data flow. The flags are KEPT as written; set connection=\"required\" "
            + "on that input unless the caller asked for these flags. Inputs: "
            + string.Join(", ", inputs.Select(e => $"\"{e.Attribute("_name")?.Value}\"")) + "."));
    }

    /// <summary>
    /// The house error-input label, and ONLY that spelling. `error in (no error)` is NI's own
    /// default and belongs to a CALLEE we do not own, so matching it here would police somebody
    /// else's pane; CLAUDE.md's rule is explicit that the house name governs the terminal WE name.
    /// </summary>
    private static bool IsHouseErrorIn(string name) =>
        string.Equals(name, "error in", StringComparison.Ordinal);


    private static bool IsRequired(string connection) =>
        string.Equals(connection, "required", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Types whose non-empty <c>value</c> literal does NOT survive <c>ConvertAIXMLToVI</c>.
    ///
    /// MEASURED 2026-09-15 with one six-constant probe, converted and exported back - the only way
    /// to answer this, because the loss is silent at every other gate:
    ///
    /// <code>
    ///   string "PT-101"        -> "PT-101"   kept
    ///   path   "run.csv"       -> "run.csv"  kept
    ///   double "21.5"          -> "21.5"     kept
    ///   int32  "7"             -> "7"        kept
    ///   bool   "true"          -> "true"     kept
    ///   timestamp "3800000000" -> ""         DISCARDED
    /// </code>
    ///
    /// **The list is exactly what was measured.** Five types were checked and kept theirs; adding a
    /// type here on the grounds that it "looks similar" is the guess this repository has been caught
    /// by before. Probe it the same way and extend the table with the measurement.
    /// </summary>
    internal static bool DiscardsNonEmptyValue(string? type) =>
        type is { Length: > 0 } && type.Trim().StartsWith("timestamp", StringComparison.Ordinal);

    /// <summary>
    /// A <c>timestamp</c> carrying a non-empty <c>value</c>. The value cannot survive, so the author
    /// asked for something that will not happen and nothing downstream says so.
    ///
    /// A WARNING rather than an error, matching `enumValueIsALabel` and `enumValueOutOfRange` - the
    /// other two silently-discarded-value faults. And NOT repaired, unlike the enum label: there is
    /// no non-empty timestamp literal to repair it to, which is the whole point.
    ///
    /// WHY IT MATTERS MORE THAN A LOST CONSTANT. Measured 2026-09-14 on a real LUnit suite: a
    /// generated round-trip test authors the written value AND the Expected constant in the same
    /// document, so BOTH are discarded and the assertion compares empty with empty and PASSES. A
    /// green test that pins nothing is worse than a failing one, because nothing prompts a second
    /// look. `docs/cold-build-alarmgate.md` §3.
    /// </summary>
    private static void CheckTimestampValues(XElement root, List<Finding> findings)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Name.LocalName is not ("Control" or "Indicator" or "Constant")) continue;
            if (!DiscardsNonEmptyValue((string?)element.Attribute("type"))) continue;
            if ((string?)element.Attribute("value") is not { Length: > 0 } value) continue;

            // SINCE 2026-11-29 the composer WRITES a timestamp literal - ISO 8601 or LabVIEW
            // seconds - measured read back exactly by LabVIEW (NI's converter, removed 2026-12-21,
            // dropped every value). A literal it can read is no finding; one it cannot is a
            // warning: the composer refuses that one by name.
            if (ComValues.Timestamp(LabVIEWMcp.Tools.ConstantTools.Unescape(value, keepSeparators: false)) is not null)
                continue;

            findings.Add(new Finding(Severity.Warning, "timestampValueDiscarded",
                $"\"{element.Attribute("_name")?.Value ?? element.Name.LocalName}\" is a timestamp "
                + $"carrying value=\"{value}\", which is no timestamp literal: the composer refuses it. "
                + "Write ISO 8601 (2026-11-29T12:34:56.789Z) or LabVIEW seconds since 1904 (3847000000.5).",
                (string?)element.Attribute("uid")));
        }
    }

    internal const string StringValueQuoted = "stringValueQuoted";

    /// <summary>
    /// A SCALAR string whose whole value stands in double quotes. An ARRAY item is quoted to keep its
    /// spaces and commas and loses the quotes; a scalar keeps them as text. Seen in the ATM of
    /// 2027-01-01 (run 21): <c>value="&amp;quot; - Amount&amp;quot;"</c> put the quotes into the test
    /// labels, and three VIs were generated again after the suite was green.
    ///
    /// A WARNING and never repaired: a text that really starts and ends with a quote is legal. Of the
    /// 1683 string values in the exports of NI's VIs one does, and it holds further quotes inside,
    /// which is why such a value is left alone.
    /// </summary>
    private static void CheckQuotedStrings(XElement root, List<Finding> findings)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Name.LocalName is not ("Control" or "Indicator" or "Constant")) continue;
            if (((string?)element.Attribute("type"))?.Trim() != "string") continue;
            if ((string?)element.Attribute("value") is not { Length: >= 2 } value) continue;
            if (value[0] != '"' || value[^1] != '"' || value.IndexOf('"', 1) != value.Length - 1) continue;

            findings.Add(new Finding(Severity.Warning, StringValueQuoted,
                $"\"{element.Attribute("_name")?.Value ?? element.Name.LocalName}\" is a scalar string "
                + $"whose value stands in quotes, and the quotes are part of the text: [{value}]. Only an "
                + $"ARRAY item is quoted. Write value=\"{value[1..^1]}\" - a scalar keeps its spaces and "
                + "commas without them - unless the text is to hold the quotes.",
                (string?)element.Attribute("uid")));
        }
    }

    /// <summary>
    /// <c>timeoutin="&lt;net&gt;"</c> on an Event Structure wires its TIMEOUT terminal, like a Case
    /// Structure's <c>selectin</c>. It is OUR attribute: NI's format has none for that terminal
    /// (154 of 154 Event Structures in NI's exports); the composer wires it - measured 2026-11-19,
    /// a 50 ms timeout handled three times in 186 ms. Fine on an Event Structure (NI's converter,
    /// removed 2026-12-21, refused it, which was a warning until then); an ERROR anywhere else,
    /// where nothing reads it.
    /// </summary>
    private static void CheckEventTimeoutInput(XElement root, List<Finding> findings)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            if ((string?)element.Attribute("timeoutin") is not { } net) continue;
            var isEvent = element.Name.LocalName == "Structure"
                && (string?)element.Attribute("_name") == "Event Structure";
            if (!isEvent)
            {
                findings.Add(new Finding(Severity.Error, "timeoutinNotOnEventStructure",
                    $"timeoutin=\"{net}\" sits on a {element.Name.LocalName} "
                    + $"\"{element.Attribute("_name")?.Value}\"; only an Event Structure has a timeout "
                    + "terminal, and nothing reads the attribute anywhere else.",
                    (string?)element.Attribute("uid")));
            }
        }
    }

    /// <summary>
    /// A <c>{LV.WebBrowser}</c> Property or Invoke Node BOUND to a front-panel control - through
    /// <c>link=</c>, or through a <c>VI Server Reference</c> node on its <c>reference</c> input.
    /// AIXML has no Web Browser control: NI's own export writes one as <c>type="string"</c>, so the
    /// document makes a STRING, and the node is bound to it. Measured 2026-10-02 (and reported from
    /// the field on 2026-10-01, NI's unmodified example export included): ValidateAIXML answers
    /// <c>Invalid method</c> for both spellings, and ConvertAIXMLToVI writes the file anyway, eBad,
    /// with the node retyped to <c>{LV.String}</c>.
    /// A WARNING, not an error: the validator refuses the document already, and this only says why
    /// and which route works. A {LV.WebBrowser} node fed by a refnum CONTROL or wire is fine -
    /// measured, it validates and runs.
    /// </summary>
    private static void CheckWebBrowserReference(XElement root, List<Finding> findings)
    {
        var references = root.Descendants("Node")
            .Where(n => (string?)n.Attribute("_name") == "VI Server Reference")
            .SelectMany(n => (((string?)n.Attribute("outputs")) ?? "").Split(',')
                .Select(p => p[(p.LastIndexOf(':') + 1)..]).Where(net => net.Length > 0))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var node in root.Descendants("Node"))
        {
            if ((string?)node.Attribute("type") != "{LV.WebBrowser}") continue;
            var link = (string?)node.Attribute("link");
            var feed = (((string?)node.Attribute("inputs")) ?? "").Split(',')
                .FirstOrDefault(p => p.StartsWith("reference:", StringComparison.Ordinal))?["reference:".Length..];
            var bound = link is { Length: > 0 } ? $"link=\"{link}\""
                      : feed is { Length: > 0 } && references.Contains(feed) ? "a VI Server Reference" : null;
            if (bound is null) continue;
            findings.Add(new Finding(Severity.Warning, "webBrowserReferenceNotAuthorable",
                $"This {{LV.WebBrowser}} {node.Attribute("_name")?.Value ?? "node"} is bound to a "
                + $"front-panel control through {bound}, and AIXML cannot create a Web Browser control "
                + "- it writes one as a STRING, so the node is bound to a string. Measured (NI's "
                + "converter, removed 2026-12-21): ValidateAIXML answered `Invalid method`, and "
                + "ConvertAIXMLToVI wrote an eBad VI with the node retyped to {LV.String}; NI's own "
                + "export of a Web Browser example does the "
                + "same. The route that works: author a refnum STAND-IN control of type "
                + "ref{LV.WebBrowser} and wire it into the node, put the program into a panel that "
                + "holds the real control (lvai_graft_diagram allowNewControls), then turn the "
                + "stand-in into a bound reference with lvai_bind_control_references.",
                (string?)node.Attribute("uid")));
        }
    }

    /// <summary>
    /// Palette functions that LOOK like primitives and are XNodes, each with the plain subVI that
    /// does its work. Measured 2026-11-11 on LabVIEW 2026: <c>&lt;Node _name="Match Regular
    /// Expression"/&gt;</c> is Error 53 "Manager call not supported" from NI's ConvertAIXMLToVI
    /// (naming nothing) and "not a primitive this prototype knows" from the pylabview composer -
    /// the palette lists it as <c>Match Regular Expression.xnode</c> (vi.lib\regexp). A
    /// <c>Call</c> of its Execute VI validates on grpc, composes on pylabview and RUNS: capture
    /// groups come back in <c>matched substrings</c>. Reported from the field as "it refused
    /// Match Regular Expression, so the text helper uses Match Pattern".
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (string Target, string Terminals)> XNodeCallRoutes =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["Match Regular Expression"] = ("Match Regular Expression_Execute.vi",
                "inputs `input string` and `regular expression` (both required), `offset (0)`, "
                + "`ignore case? (F)`, `multiline? (F)`, `error in (no error)`; outputs `whole match`, "
                + "`matched substrings` (array of the capture groups), `before match`, `after match`, "
                + "`whole match offset`, `error out`"),
        };

    /// <summary>
    /// A <c>Node</c> naming a palette function that is an XNode (<see cref="XNodeCallRoutes"/>).
    /// An ERROR: neither backend converts it, and NI's refusal does not name the node.
    /// </summary>
    private static void CheckXNodeWrittenAsNode(XElement root, List<Finding> findings)
    {
        foreach (var node in root.Descendants("Node"))
        {
            var name = (string?)node.Attribute("_name");
            if (name is null || !XNodeCallRoutes.TryGetValue(name, out var route)) continue;
            findings.Add(new Finding(Severity.Error, "xnodeWrittenAsNode",
                $"`{name}` is an XNode, not a primitive, so no AIXML `Node` can be named after it: "
                + "the composer refuses it. Either CALL THE XNODE - "
                + $"`<Call target=\"{name}.xnode\" .../>` with inputs `input string`, `regular expression`, "
                + "`offset (0)`, `ignore case? (F)`, `multiline? (F)`, `error in` and outputs `before match`, "
                + "`whole match`, `after match`, `offset past match`, `error out`; lvai_generate_vi places "
                + "the real XNode (no capture groups) - or, for the capture groups, call the VI that does "
                + $"its work: `<Call target=\"{route.Target}\" .../>` - {route.Terminals}.",
                (string?)node.Attribute("uid")));
        }
    }

    /// <summary>
    /// A <c>New VI Object</c> with neither <c>style</c> nor <c>path</c> wired (issue #203). LabVIEW
    /// needs one of them - <c>style</c> names the object to create, <c>path</c> a subVI to drop -
    /// and breaks the VI otherwise: "New VI Object: Contains unwired or bad terminal". Measured
    /// 2026-12-11 on LabVIEW 2026: the issue's probe broken; the same with a U32 <c>style</c>
    /// constant, or with an empty path on <c>path</c>, executable. Each of the 19 New VI Object
    /// calls in <c>examples\Application Control\VI Scripting</c> wires exactly one of the two.
    /// </summary>
    private static void CheckNewViObjectStyleOrPath(XElement root, List<Finding> findings)
    {
        foreach (var node in root.Descendants("Node")
                     .Where(n => (string?)n.Attribute("_name") == "New VI Object"))
        {
            var ins = Terminals(node, "inputs");
            if (ins.GetValueOrDefault("style") is { Length: > 0 } || ins.GetValueOrDefault("path") is { Length: > 0 })
                continue;
            findings.Add(new Finding(Severity.Error, NewViObjectWithoutStyleOrPath,
                "`New VI Object` has neither `style` nor `path` wired, and LabVIEW needs one of them: it breaks " +
                "the VI with \"New VI Object: Contains unwired or bad terminal\". Wire `style` (a uint32 style id: " +
                "the object to create, as NI's VI Scripting examples do) or `path` (a subVI file to drop). " +
                "`path` alone is NOT required - it is the missing `style` that breaks the node.",
                (string?)node.Attribute("uid")));
        }
    }

    /// <summary>
    /// A comparison against a constant 0 where LabVIEW has the primitive (`Less Than 0?` ...), and
    /// an Add / Subtract of a constant 1 where it has `Increment` / `Decrement` - user-forum feedback
    /// of 2026-11-11: "instead of Less Than 0, it uses Less Than, and wires a constant of 0, then
    /// labels it Zero". Key: (node, the zero/one constant is the y input). The replacement takes the
    /// OTHER input as its `x`.
    /// </summary>
    internal static readonly IReadOnlyDictionary<(string Node, bool ConstantIsY), string> ConstantPrimitives =
        new Dictionary<(string, bool), string>
        {
            [("Less?", true)] = "Less Than 0?", [("Less?", false)] = "Greater Than 0?",
            [("Greater?", true)] = "Greater Than 0?", [("Greater?", false)] = "Less Than 0?",
            [("Equal?", true)] = "Equal To 0?", [("Equal?", false)] = "Equal To 0?",
            [("Not Equal?", true)] = "Not Equal To 0?", [("Not Equal?", false)] = "Not Equal To 0?",
            [("Less Or Equal?", true)] = "Less Or Equal To 0?", [("Less Or Equal?", false)] = "Greater Or Equal To 0?",
            [("Greater Or Equal?", true)] = "Greater Or Equal To 0?", [("Greater Or Equal?", false)] = "Less Or Equal To 0?",
            [("Add", true)] = "Increment", [("Add", false)] = "Increment",
            [("Subtract", true)] = "Decrement",
        };

    /// <summary>The net a terminal of an `inputs`/`outputs` list is wired to, by terminal name.</summary>
    private static Dictionary<string, string> Terminals(XElement e, string attribute) =>
        (((string?)e.Attribute(attribute)) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => (Name: p[..Math.Max(0, p.IndexOf(':'))], Net: p[(p.IndexOf(':') + 1)..]))
            .Where(t => t.Name.Length > 0)
            .GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First().Net, StringComparer.Ordinal);

    private static void CheckPrimitiveForConstant(XElement root, List<Finding> findings)
    {
        // the value of each numeric scalar constant, by the net it drives
        var constants = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var c in root.Descendants("Constant"))
        {
            var type = ((string?)c.Attribute("type") ?? "").Trim();
            if (type.Contains('{') || type is "string" or "bool" or "path" or "") continue;
            if (!double.TryParse((string?)c.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            foreach (var net in Terminals(c, "outputs").Values.Where(n => n.Length > 0)) constants[net] = v;
        }
        foreach (var node in root.Descendants("Node"))
        {
            var name = (string?)node.Attribute("_name") ?? "";
            var ins = Terminals(node, "inputs");
            if (!ins.TryGetValue("x", out var x) || !ins.TryGetValue("y", out var y)) continue;
            var wanted = name is "Add" or "Subtract" ? 1.0 : 0.0;
            foreach (var constantIsY in new[] { true, false })
            {
                var (mine, other) = constantIsY ? (y, x) : (x, y);
                if (!constants.TryGetValue(mine, out var value) || value != wanted) continue;
                if (constants.ContainsKey(other)) continue;            // two constants: nothing to say
                if (!ConstantPrimitives.TryGetValue((name, constantIsY), out var primitive)) continue;
                findings.Add(new Finding(Severity.Warning, "primitiveForConstant",
                    $"`{name}` with a constant {wanted} on its {(constantIsY ? "y" : "x")} input is the primitive " +
                    $"`{primitive}` on the other input - write `<Node _name=\"{primitive}\" inputs=\"x:{other}\" .../>` " +
                    "and drop the constant. A LabVIEW developer reads the primitive at a glance; a compare node fed a " +
                    "labelled constant reads as code written by someone who did not know it (user-forum feedback).",
                    (string?)node.Attribute("uid")));
                break;
            }
        }
    }

    /// <summary>
    /// `Unbundle By Name` of an error cluster's `status` alone, into a boolean function or a stop
    /// terminal - user-forum feedback of 2026-11-11: "it doesn't run error wires into boolean
    /// operations; it will unbundle by name, then use the Status, often running it through a NOT".
    /// Measured the same day on the pylabview backend: an error cluster wired straight into `Not`,
    /// `Or` and a While Loop's stop terminal composes, runs and reads `status`. A Case selector is
    /// left out: a Case Structure with `Error` / `No Error` frames did not compose yet.
    /// </summary>
    private static readonly HashSet<string> TakesAnErrorCluster =
        new(StringComparer.Ordinal) { "Not", "And", "Or", "Exclusive Or", "Not And", "Not Or" };

    private static void CheckErrorStatusUnbundled(XElement root, List<Finding> findings)
    {
        var consumers = new Dictionary<string, List<XElement>>(StringComparer.Ordinal);
        foreach (var e in root.Descendants().Where(e => e.Attribute("inputs") is not null))
            foreach (var net in Terminals(e, "inputs").Values.Where(n => n.Length > 0))
                (consumers.TryGetValue(net, out var list) ? list : consumers[net] = []).Add(e);

        foreach (var unbundle in root.Descendants("Node")
                     .Where(n => (string?)n.Attribute("_name") == "Unbundle By Name"
                                 && ((string?)n.Attribute("fields") ?? "").Trim() == "status"))
        {
            if (!Terminals(unbundle, "outputs").TryGetValue("status", out var status) || status.Length == 0) continue;
            if (!consumers.TryGetValue(status, out var users) || users.Count == 0) continue;
            if (!users.All(u => u.Name.LocalName == "Condition"
                                || u.Name.LocalName == "Node" && TakesAnErrorCluster.Contains((string?)u.Attribute("_name") ?? "")))
                continue;
            var source = Terminals(unbundle, "inputs").GetValueOrDefault("input cluster") ?? "";
            findings.Add(new Finding(Severity.Warning, "errorStatusUnbundled",
                "`Unbundle By Name` reads only `status` and feeds " +
                string.Join(", ", users.Select(u => u.Name.LocalName == "Condition" ? "a stop terminal" : $"`{u.Attribute("_name")?.Value}`").Distinct()) +
                $" - if `{source}` is an error cluster, wire it STRAIGHT into them: LabVIEW's boolean functions and " +
                "the loop's stop terminal take an error cluster and read its status (measured on Not, Or and a stop " +
                "terminal). Drop the Unbundle; a `Not` behind it usually goes too (stop on error = the error " +
                "wire on a `stop` terminal).",
                (string?)unbundle.Attribute("uid")));
        }
    }

    /// <summary>
    /// The keys of the execution-settings trailer, <c>&lt;?lvmcp exec ...?&gt;</c> after
    /// <c>&lt;/VI&gt;</c>, that the pylabview composer writes back (aixml2vi.py; the reader's
    /// EXEC_KEPT plus the Instrument bit). The composer silently SKIPS any other key and any value
    /// that is not an integer - <c>IsReentrant="true"</c> would compose a non-reentrant VI with no
    /// word - so the check refuses both.
    /// </summary>
    internal static readonly IReadOnlySet<string> ExecTrailerKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "IsReentrant", "PooledReentrancy", "IsSubroutine", "Priority", "PrefExecSyst", "SaveParallel", "InStBit4",
    };

    private static readonly Regex ExecTrailer = new(@"<\?lvmcp\s+exec\s+([^?]*)\?>", RegexOptions.Compiled);
    private static readonly Regex ExecPair = new(@"(\w+)=""([^""]*)""", RegexOptions.Compiled);

    /// <summary>
    /// The execution-settings trailer is the AUTHORED way to make a VI reentrant on the pylabview
    /// backend (docs/aixml-reference.md, "Execution settings"). Measured 2026-11-11 over COM
    /// (<c>IsReentrant</c>, <c>ReentrancyType</c>), and kept by LabVIEW's own save: IsReentrant 0 /
    /// PooledReentrancy 0 is not reentrant, 1/0 preallocated clones, 1/1 shared clones. LabVIEW also
    /// reads SaveParallel 1 as reentrant - what its Save for Previous writes (2026-12-20).
    /// </summary>
    private static void CheckExecTrailer(string xml, List<Finding> findings)
    {
        var end = xml.LastIndexOf("</VI>", StringComparison.Ordinal);
        if (end < 0) return;
        foreach (Match trailer in ExecTrailer.Matches(xml, end))
        {
            foreach (Match pair in ExecPair.Matches(trailer.Groups[1].Value))
            {
                var (key, value) = (pair.Groups[1].Value, pair.Groups[2].Value);
                if (!ExecTrailerKeys.Contains(key))
                    findings.Add(new Finding(Severity.Error, "execTrailerUnknownKey",
                        $"`{key}` in <?lvmcp exec?> is not an execution setting the composer writes - it is "
                        + "dropped without a word. Known: " + string.Join(", ", ExecTrailerKeys)
                        + ". Reentrancy is IsReentrant=\"1\" with PooledReentrancy=\"1\" (shared clones) "
                        + "or \"0\" (preallocated clones)."));
                else if (!Regex.IsMatch(value, @"^-?\d+$"))
                    findings.Add(new Finding(Severity.Error, "execTrailerValueNotNumeric",
                        $"{key}=\"{value}\" in <?lvmcp exec?> is not an integer, and the composer drops a "
                        + $"value it cannot read without a word - the VI would keep the default. Write "
                        + $"{key}=\"1\" or \"0\"."));
            }
        }
    }

    /// <summary>
    /// The keys of the front panel window trailer, <c>&lt;?lvmcp window ...?&gt;</c> after
    /// <c>&lt;/VI&gt;</c> (aixml2vi.py WINDOW_KEYS): VI Server's Panel Bounds as left/top/width/height,
    /// scrollBars and the window behavior. The composer REFUSES any other key or a value it cannot
    /// write, which costs a round trip - so both are named here first.
    /// </summary>
    internal static readonly IReadOnlyList<string> WindowTrailerKeys =
        ["left", "top", "width", "height", "scrollBars", "behavior"];

    /// <summary>The window behaviors the composer writes (aixml2vi.py WINDOW_BEHAVIORS).</summary>
    internal static readonly IReadOnlyList<string> WindowBehaviors = ["default", "floating", "floating/auto-hide", "modal"];

    /// <summary>Largest panel width/height and |left|, |top| the composer takes (aixml2vi.py WINDOW_MAX_SIZE/POS).</summary>
    internal const int WindowMaxSize = 16384, WindowMaxPos = 16384;

    private static readonly Regex WindowTrailer = new(@"<\?lvmcp\s+window\s+([^?]*)\?>", RegexOptions.Compiled);

    /// <summary>
    /// The window trailer (docs/aixml-reference.md "Panel window", measured 2026-12-01): every key
    /// known, left/top/width/height integers (width and height 1..16384 px, the content area a
    /// user sees), scrollBars true or false, behavior one of <see cref="WindowBehaviors"/>.
    /// </summary>
    private static void CheckWindowTrailer(string xml, List<Finding> findings)
    {
        var end = xml.LastIndexOf("</VI>", StringComparison.Ordinal);
        if (end < 0) return;
        foreach (Match trailer in WindowTrailer.Matches(xml, end))
        {
            foreach (Match pair in ExecPair.Matches(trailer.Groups[1].Value))
            {
                var (key, value) = (pair.Groups[1].Value, pair.Groups[2].Value);
                string? problem = key switch
                {
                    "left" or "top" => !Regex.IsMatch(value, @"^-?\d+$") ? "is not an integer (pixels)"
                        : Math.Abs(Pixels(value)) > WindowMaxPos
                            ? $"lies beyond +-{WindowMaxPos} px" : null,
                    "width" or "height" => !Regex.IsMatch(value, @"^-?\d+$") ? "is not an integer (pixels)"
                        : Pixels(value) is < 1 or > WindowMaxSize
                            ? $"must be 1..{WindowMaxSize} px - the panel's visible content area" : null,
                    "scrollBars" => value is "true" or "false" ? null : "is not \"true\" or \"false\"",
                    "behavior" => WindowBehaviors.Any(b => Squash(b) == Squash(value)) ? null
                        : "is not one of " + string.Join(", ", WindowBehaviors),
                    _ => null,
                };
                if (!WindowTrailerKeys.Contains(key))
                    findings.Add(new Finding(Severity.Error, "windowTrailerUnknownKey",
                        $"`{key}` in <?lvmcp window?> is not a window setting the composer writes, and it refuses " +
                        "the whole document. Known: " + string.Join(", ", WindowTrailerKeys) + " - left/top/width/height " +
                        "are VI Server's Panel Bounds (the content area, without the window frame)."));
                else if (problem is not null)
                    findings.Add(new Finding(Severity.Error, "windowTrailerValueInvalid",
                        $"{key}=\"{value}\" in <?lvmcp window?> {problem}; the composer refuses the document."));
            }
        }

        static string Squash(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z]", "");
        static long Pixels(string v) => long.TryParse(v, System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : long.MaxValue;
    }

    /// <summary>
    /// <c>look=</c> (<see cref="ControlLooks"/>, issue #186): the composer REFUSES a look it does not
    /// know, a Boolean's look on another type and a ring's look on a control that is no ring
    /// (<c>style="Ring"</c> with <c>items=</c>) - each an error here first. On a Constant it is
    /// ignored: a warning. Kept equal to aixml_lint.check_look.
    /// </summary>
    private static void CheckLook(XElement root, List<Finding> findings)
    {
        foreach (var el in root.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator" or "Constant"))
        {
            if ((string?)el.Attribute(ControlLooks.Attribute) is not { } raw) continue;
            var uid = (string?)el.Attribute("uid");
            var name = UnescapeAixml((string?)el.Attribute("_name") ?? "");
            var tag = el.Name.LocalName;
            if (tag == "Constant")
            {
                findings.Add(new Finding(Severity.Warning, "lookOnConstant",
                    $"Constant '{name}' carries look=\"{raw}\": the composer builds a look on a front-panel Control "
                    + "or Indicator only and ignores it here. Remove it.", uid));
                continue;
            }
            if (ControlLooks.Resolve(UnescapeAixml(raw)) is not { } look)
            {
                findings.Add(new Finding(Severity.Error, "lookUnknown",
                    $"{tag} '{name}': look=\"{raw}\" is not a look the composer knows - it refuses the whole "
                    + $"document. Known looks: {ControlLooks.Known}. Omit look= for the default.", uid));
                continue;
            }
            var type = ((string?)el.Attribute("type") ?? "").Trim();
            if (ControlLooks.Names[look].Class == "stdBool" && type != "bool")
                findings.Add(new Finding(Severity.Error, "lookWrongType",
                    $"{tag} '{name}': look=\"{look}\" is a Boolean's look, on type {type} - the composer refuses "
                    + "the whole document.", uid));
            else if (ControlLooks.Names[look].Class is "stdSlide" or "stdKnob" or "scrollbar"
                     && !Regex.IsMatch(type, @"^(u?int(8|16|32|64)|single|double|extended)(\{|$)"))
                findings.Add(new Finding(Severity.Error, "lookWrongType",
                    $"{tag} '{name}': look=\"{look}\" is the look of a number, on type {type} - the composer refuses "
                    + "the whole document.", uid));
            else if (ControlLooks.Names[look].Class == "stdRing" && (string?)el.Attribute("style") != "Ring"
                     && (el.Attribute("items") is null || type.Contains('{')))
                findings.Add(new Finding(Severity.Error, "lookWrongType",
                    $"{tag} '{name}': look=\"{look}\" is a ring's look and needs style=\"Ring\" with items= - the "
                    + "composer refuses the whole document.", uid));
        }
    }

    /// <summary>
    /// <c>visible=</c> / <c>disabled=</c> / <c>captionVisible=</c> on a Control or Indicator
    /// (<see cref="FrontPanelState"/>, measured 2026-12-01), and <c>caption=</c>: empty, or a
    /// captionVisible without it, is an error. The composer REFUSES a value it does not know, which
    /// costs a round trip - so it is named here first, as an error. On a Constant every one of them
    /// is ignored by the composer: a warning. Kept equal to aixml_lint.check_front_panel_state.
    /// </summary>
    private static void CheckFrontPanelState(XElement root, List<Finding> findings)
    {
        foreach (var el in root.Descendants())
            if ((string?)el.Attribute(FrontPanelState.NodeLabelAttribute) is { } shownName
                && (shownName.Length == 0 && el.Attribute("link") is null || el.Name.LocalName is not ("Call" or "Node" or "Structure")))
                findings.Add(new Finding(Severity.Error, "nodeLabelInvalid",
                    $"{el.Name.LocalName} {(string?)el.Attribute("uid")}: nodeLabel=\"{shownName}\": the name a Call, Node or "
                    + "Structure SHOWS on the diagram; omit it for none (empty only on a node with link=, whose own name is then hidden). "
                    + "The composer refuses the whole document.",
                    (string?)el.Attribute("uid")));
        foreach (var el in root.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator" or "Constant"))
        {
            foreach (var (attribute, allowed) in FrontPanelState.Values)
            {
                if ((string?)el.Attribute(attribute) is not { } value) continue;
                var label = UnescapeAixml((string?)el.Attribute("_name") ?? "");
                if (el.Name.LocalName == "Constant")
                    findings.Add(new Finding(Severity.Warning, "frontPanelStateOnConstant",
                        $"Constant '{label}' carries {attribute}=\"{value}\": a diagram constant has no front-panel "
                        + "state, and the composer ignores it. Remove it.",
                        (string?)el.Attribute("uid")));
                else if (!allowed.Contains(value, StringComparer.Ordinal))
                    findings.Add(new Finding(Severity.Error, "frontPanelStateUnknown",
                        $"{el.Name.LocalName} '{label}': {attribute}=\"{value}\" is not one of "
                        + string.Join(", ", allowed.Select(a => $"\"{a}\""))
                        + " - the composer refuses the whole document. " + (attribute == "captionVisible"
                            ? "captionVisible=\"false\" keeps the caption hidden; omit it for a shown caption."
                            : "disabled=\"true\" is Disabled, disabled=\"grayed\" Disabled and Grayed Out, "
                              + "visible=\"false\" hidden; omit either for the default (visible, enabled)."),
                        (string?)el.Attribute("uid")));
            }
            // caption= is free TEXT: a Constant has none, an empty one and a captionVisible
            // without it are refused by the composer (aixml2vi.caption_wanted)
            var uid = (string?)el.Attribute("uid");
            var name = UnescapeAixml((string?)el.Attribute("_name") ?? "");
            var caption = (string?)el.Attribute(FrontPanelState.CaptionAttribute);
            if (el.Name.LocalName == "Constant")
            {
                CheckConstantLabel(el, name, uid, findings);
                if (caption is not null)
                    findings.Add(new Finding(Severity.Warning, "frontPanelStateOnConstant",
                        $"Constant '{name}' carries caption=\"{caption}\": a diagram constant has no caption, and "
                        + "the composer ignores it. Remove it.", uid));
                if ((string?)el.Attribute(FrontPanelState.TipStripAttribute) is { } constantTip)
                    findings.Add(new Finding(Severity.Warning, "frontPanelStateOnConstant",
                        $"Constant '{name}' carries tipStrip=\"{constantTip}\": a diagram constant has no tip "
                        + "strip, and the composer ignores it. Remove it.", uid));
                if ((string?)el.Attribute(FrontPanelState.FormatAttribute) is { } constantFormat)
                    findings.Add(new Finding(Severity.Warning, "frontPanelStateOnConstant",
                        $"Constant '{name}' carries format=\"{constantFormat}\": the composer writes a display format "
                        + "on a front-panel Control or Indicator only and ignores it here. Remove it.", uid));
                continue;
            }
            if ((string?)el.Attribute(FrontPanelState.LabelVisibleAttribute) is { } shown && shown is not ("true" or "false"))
                findings.Add(new Finding(Severity.Error, "labelVisibleUnknown",
                    $"{el.Name.LocalName} '{name}': labelVisible=\"{shown}\" is not \"true\" or \"false\" - the composer "
                    + "refuses the whole document. labelVisible=\"false\" hides the label; omit it for the default (shown).",
                    uid));
            CheckDisplayFormat(el, name, uid, findings);
            if ((string?)el.Attribute(FrontPanelState.ButtonTextAttribute) is { } button
                && ((string?)el.Attribute("type") != "bool" || button.Count(c => c == ',') is not (0 or 1 or 3)))
                findings.Add(new Finding(Severity.Error, "buttonTextInvalid",
                    $"{el.Name.LocalName} '{name}': buttonText=\"{button}\": the text on a BOOLEAN - one, two (off,on) or "
                    + "four, a comma inside a text as \\2C. The composer refuses the whole document.", uid));
            foreach (var way in new[] { FrontPanelState.ShowAttribute, FrontPanelState.HideAttribute })
            {
                var strange = ((string?)el.Attribute(way) ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Where(i => !FrontPanelState.VisibleItems.Contains(Regex.Replace(i, @"^(Digital Display) \d+$", "$1"))).ToList();
                if (strange.Count > 0)
                    findings.Add(new Finding(Severity.Error, "visibleItemUnknown",
                        $"{el.Name.LocalName} '{name}': {way}=\"{string.Join(',', strange)}\" is none of the visible items - the "
                        + $"composer refuses the whole document. Known: {string.Join(", ", FrontPanelState.VisibleItems)}.", uid));
            }
            if ((string?)el.Attribute(FrontPanelState.LimitsAttribute) is { } limits
                && FrontPanelState.LimitsProblem(limits, ((string?)el.Attribute("type") ?? "").Trim()) is { } badLimits)
                findings.Add(new Finding(Severity.Error, "limitsInvalid",
                    $"{el.Name.LocalName} '{name}': limits=\"{limits}\": {badLimits}. The composer refuses the whole document.", uid));
            if ((string?)el.Attribute(FrontPanelState.ScaleAttribute) is { } scale
                && FrontPanelState.ScaleProblem(scale, ControlLooks.Resolve((string?)el.Attribute("look"))) is { } badScale)
                findings.Add(new Finding(Severity.Error, "scaleInvalid",
                    $"{el.Name.LocalName} '{name}': scale=\"{scale}\": {badScale}. The composer refuses the whole document.", uid));
            if (caption is { Length: 0 })
                findings.Add(new Finding(Severity.Error, "captionEmpty",
                    $"{el.Name.LocalName} '{name}': caption=\"\" - the composer refuses the whole document. A "
                    + "caption needs text; omit caption= for none (the label is shown).", uid));
            else if (caption is null && el.Attribute("captionVisible") is not null)
                findings.Add(new Finding(Severity.Error, "captionVisibleWithoutCaption",
                    $"{el.Name.LocalName} '{name}': captionVisible= without caption= - the composer refuses the "
                    + "whole document. caption=\"text\" is a shown caption (label hidden); add "
                    + "captionVisible=\"false\" for a hidden caption with its own text.", uid));
        }
    }

    /// <summary>
    /// A constant's LABEL (<see cref="FrontPanelState.LabelVisibleAttribute"/>, 2026-12-15): the
    /// composer hides every constant's label (tidyConstants) unless it carries labelVisible="true",
    /// and refuses any other value than "true" or "false". <c>label=</c> on a Constant is no
    /// attribute at all - the gap report of 2026-12-14 wrote label="visible", and the composer
    /// dropped it in silence. Kept equal to aixml_lint.check_front_panel_state.
    /// </summary>
    private static void CheckConstantLabel(XElement el, string name, string? uid, List<Finding> findings)
    {
        if ((string?)el.Attribute(FrontPanelState.LabelVisibleAttribute) is { } shown && shown is not ("true" or "false"))
            findings.Add(new Finding(Severity.Error, "labelVisibleUnknown",
                $"Constant '{name}': labelVisible=\"{shown}\" is not \"true\" or \"false\" - the composer refuses "
                + "the whole document. labelVisible=\"true\" keeps the label shown; omit it for the default (hidden).",
                uid));
        if ((string?)el.Attribute("label") is { } label)
            findings.Add(new Finding(Severity.Warning, "labelOnConstant",
                $"Constant '{name}' carries label=\"{label}\", which is no attribute of a Constant: the composer "
                + "ignores it. The label's TEXT is _name; labelVisible=\"true\" keeps it shown.", uid));
    }

    /// <summary>
    /// <c>format=</c> on a Control or Indicator (<see cref="FrontPanelState.FormatTypes"/>, measured
    /// 2026-12-01): the composer REFUSES an empty string, one with no numeric conversion and a
    /// non-numeric type - each named here first, as an error. Deliberately minimal: text around the
    /// conversion (<c>%.1f VA</c>) is LabVIEW's. Kept equal to aixml_lint.check_front_panel_state.
    /// </summary>
    private static void CheckDisplayFormat(XElement el, string name, string? uid, List<Finding> findings)
    {
        if ((string?)el.Attribute(FrontPanelState.FormatAttribute) is not { } raw) return;
        var format = UnescapeAixml(raw);
        if (FrontPanelState.FormatProblem(format) is { } problem)
            findings.Add(new Finding(Severity.Error, "formatInvalid",
                $"{el.Name.LocalName} '{name}': {problem} - the composer refuses the whole document.", uid));
        else if (!FrontPanelState.TakesFormat((string?)el.Attribute("type")))
            findings.Add(new Finding(Severity.Error, "formatNotNumeric",
                $"{el.Name.LocalName} '{name}': format= on type \"{(string?)el.Attribute("type")}\" - a display format "
                + "is written on a numeric control only (int8 ... uint64, single, double, extended, a floating-point "
                + "number with a unit); enums, complex and fixed-point are not measured. The composer refuses the "
                + "whole document. Remove it.", uid));
    }

    /// <summary>The longest diagram comment measured rendering whole; kept equal to the lint's.</summary>
    internal const int CommentClipLength = 120;

    /// <summary>
    /// A diagram comment longer than the longest one measured rendering whole. The composer sizes the box
    /// from the text and the layout wraps it: 47, 75, 89, 101 and 120 characters came out whole at the top
    /// level and inside a Case frame (2026-12-31). Until then the limit was 45, measured 2026-09-16 and
    /// 2026-09-30 on NI's converter, removed 2026-12-21 - and two agents of one ATM build regenerated
    /// VIs over a comment of 46 and of 51 characters, about 30 s each. Counted with every `\XX` escape as the one character it stands for.
    /// A WARNING, not repaired: shortening prose is the author's call.
    /// </summary>
    private static void CheckCommentLength(XElement root, List<Finding> findings)
    {
        foreach (var label in root.Descendants("FreeLabel"))
        {
            if ((string?)label.Attribute("comment") is not { } comment) continue;
            var length = System.Text.RegularExpressions.Regex.Replace(comment, @"\\[0-9A-Fa-f]{2}", "x").Length;
            if (length <= CommentClipLength) continue;
            findings.Add(new Finding(Severity.Warning, "commentMayBeClipped",
                $"This diagram comment is {length} characters. Up to {CommentClipLength} are measured rendering "
                + "whole; a longer one takes the room of the code. Put the long explanation in the VI "
                + "description. No reason to regenerate a VI that is written.",
                (string?)label.Attribute("uid")));
        }
    }

    /// <summary>
    /// The nodes an iteration BLOCKS on until something arrives - a queue element, a notifier, an
    /// occurrence. An Event Structure is the same case and is matched as a structure.
    /// </summary>
    internal static readonly string[] BlockingNodes =
    [
        "Dequeue Element", "Preview Queue Element", "Wait on Notification",
        "Wait on Notification from Multiple", "Wait for Occurrence",
    ];

    /// <summary>
    /// A front-panel <c>&lt;Control&gt;</c> placed directly in a loop whose iteration WAITS -
    /// on <c>Dequeue Element</c>, a notifier, an occurrence or an Event Structure. WARNING.
    ///
    /// A control terminal has no inputs, so LabVIEW reads it the moment the iteration STARTS, in
    /// parallel with the node that then blocks. The value that reaches the command handler is the
    /// one the panel held BEFORE the command arrived, not the one the user typed while the loop
    /// waited. Found 2026-09-26 by the user in the seventh ATM build: the consumer read
    /// `User Input` beside its `Dequeue Element`, so `Enter` verified the PREVIOUS contents - the
    /// empty string on a first try - and the menus never filled. Every unit test was green,
    /// because a unit test hands `Handle ATM Action.vi` the input directly; validation, conversion,
    /// execState and a runForMs start-up snapshot were green too. Nothing but a person pressing
    /// the buttons saw it.
    ///
    /// THE FIX is to read the control where the event is: in the producer's event frame, sent
    /// along with the command (`Enter=12345`), or a property node chained after the wait by its
    /// error wire. A control inside a Case frame is not flagged - its read waits for the selector,
    /// which normally comes from the wait. Not repaired: moving a terminal changes the design.
    ///
    /// A WARNING and not an error because the pattern is sometimes right: over the 739 cached NI
    /// exports it fires on 5, all of them a POLLED setting - `Stop`, `Dequeue Speed`,
    /// `Notification Loop Delay (ms)`, plot options beside an Event Structure - where a value one
    /// iteration old is the intent.
    /// </summary>
    private static void CheckControlReadBeforeWait(XElement root, List<Finding> findings)
    {
        foreach (var control in root.Descendants().Where(e => e.Name.LocalName == "Control"))
        {
            var loop = control.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Structure");
            if (loop is null) continue;
            var kind = (string?)loop.Attribute("_name");
            if (kind is not ("While Loop" or "For Loop")) continue;

            var blocker = loop.Descendants().FirstOrDefault(d =>
                (d.Name.LocalName == "Node" && BlockingNodes.Contains((string?)d.Attribute("_name")))
                || (d.Name.LocalName == "Structure" && (string?)d.Attribute("_name") == "Event Structure"));
            if (blocker is null) continue;

            var name = control.Attribute("_name")?.Value ?? "Control";
            findings.Add(new Finding(Severity.Warning, "controlReadBeforeWait",
                $"Control \"{name}\" sits directly in a {kind} that waits on "
                + $"{(string?)blocker.Attribute("_name")}. A control terminal is read when the "
                + "iteration STARTS, before the wait returns - so the handler gets the value the "
                + "panel held before the event, not what the user entered meanwhile. Measured in the "
                + "seventh ATM build: Enter verified the previous User Input, with every unit test "
                + "green. Read it where the event is (in the producer's event frame, sent with the "
                + "command), or through a property node chained after the wait by its error wire. "
                + "Harmless for a setting POLLED once per iteration, such as a stop button or a "
                + "delay - 5 of 739 NI examples do that on purpose; wrong for data a command acts on.",
                (string?)control.Attribute("uid")));
        }
    }

    /// <summary>
    /// A call into a DQMH module's library that is not wired BEFORE that library's
    /// <c>Stop Module.vi</c> on the same diagram. WARNING, code <c>stopModuleNotLast</c>.
    ///
    /// Nothing orders two nodes that no wire connects, so Stop Module then runs in parallel with
    /// the request, and the module may stop before it answers. Session-7 report M7, 2026-11-03:
    /// every Request and Wait for Reply of a headless caller timed out (403686 after the module's
    /// 5 s), on the user's module and on Delacor's untouched template alike, and the run route was
    /// suspected. The cause was the caller: Stop Module took its `error in` from Synchronize Module
    /// Events, beside the request. Measured on LabVIEW 2026 over the same ActiveX route: wired that
    /// way, 403686 after 5.4 s; with Stop Module wired after the request's `error out`, the reply in
    /// 1.2 s, twice. Each structure on the diagram counts as one node - anything wired out of it
    /// waits for all of it - and a call in another diagram than Stop Module's is not judged.
    /// </summary>
    private static void CheckStopModuleNotLast(XElement root, List<Finding> findings)
    {
        foreach (var stop in root.Descendants("Call"))
        {
            if (DqmhCall(stop) is not { IsStop: true } stopCall || stop.Parent is not { } diagram) continue;

            XElement? On(XElement e)
            {
                var x = e;
                while (x.Parent is not null && x.Parent != diagram) x = x.Parent;
                return x.Parent == diagram ? x : null;
            }

            var producer = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var e in diagram.Descendants())
                if (On(e) is { } rep)
                    foreach (var net in NetsOf((string?)e.Attribute("outputs")))
                        producer[net] = rep;
            var next = new Dictionary<XElement, HashSet<XElement>>();
            foreach (var e in diagram.Descendants())
                if (On(e) is { } rep)
                    foreach (var net in NetsOf((string?)e.Attribute("inputs")))
                        if (producer.TryGetValue(net, out var from) && from != rep)
                        {
                            if (!next.TryGetValue(from, out var set)) next[from] = set = [];
                            set.Add(rep);
                        }

            bool Reaches(XElement from, XElement to)
            {
                var seen = new HashSet<XElement> { from };
                var queue = new Queue<XElement>([from]);
                while (queue.TryDequeue(out var x))
                    foreach (var y in next.GetValueOrDefault(x) ?? [])
                    {
                        if (y == to) return true;
                        if (seen.Add(y)) queue.Enqueue(y);
                    }
                return false;
            }

            foreach (var call in diagram.Descendants("Call"))
            {
                if (call == stop || DqmhCall(call) is not { IsStop: false } other
                    || !string.Equals(other.Library, stopCall.Library, StringComparison.OrdinalIgnoreCase)
                    || On(call) is not { } rep || Reaches(rep, stop))
                    continue;
                var after = Reaches(stop, rep);
                findings.Add(new Finding(Severity.Warning, StopModuleNotLast,
                    $"{other.Vi} of {other.Library} is not wired before its Stop Module.vi (uid " +
                    $"{(string?)stop.Attribute("uid")}): " +
                    (after
                        ? "it runs AFTER the module was stopped. "
                        : "no wire orders the two, so they run in parallel and the module may stop " +
                          "before it answers - a Request and Wait for Reply then times out (403686) " +
                          "after the module's timeout. ") +
                    "Measured 2026-11-03 on Delacor's own template: 403686 after 5.4 s with Stop " +
                    "Module wired beside the request, the reply in 1.2 s with it wired after. Wire " +
                    "Stop Module's error in from the last call's error out.",
                    (string?)call.Attribute("uid")));
            }
        }
    }

    /// <summary>The code of <see cref="CheckStopModuleNotLast"/>.</summary>
    internal const string StopModuleNotLast = "stopModuleNotLast";

    /// <summary>A Call into a library, `Lib.lvlib\3AVI.vi`, split; null for any other target.</summary>
    private static (string Library, string Vi, bool IsStop)? DqmhCall(XElement call)
    {
        var target = ((string?)call.Attribute("target") ?? "").Replace("\\3A", ":", StringComparison.OrdinalIgnoreCase);
        var colon = target.IndexOf(".lvlib:", StringComparison.OrdinalIgnoreCase);
        if (colon < 0) return null;
        var library = target[..(colon + ".lvlib".Length)];
        var vi = target[(colon + ".lvlib:".Length)..];
        return (library, vi, string.Equals(vi, "Stop Module.vi", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The net names of an `inputs`/`outputs` list: what follows each entry's last colon.</summary>
    private static IEnumerable<string> NetsOf(string? list)
    {
        if (string.IsNullOrEmpty(list)) yield break;
        foreach (var entry in list.Split(','))
        {
            var colon = entry.LastIndexOf(':');
            if (colon < 0) continue;
            var net = entry[(colon + 1)..].Trim();
            if (net.Length > 0) yield return net;
        }
    }

    /// <summary>
    /// A document whose <c>_name</c> ends in <c>.vim</c>. WARNING, not an error, and deliberately
    /// NOT repaired.
    ///
    /// AIXML cannot produce a working malleable VI - <see cref="MalleableVi"/> has the five-arm
    /// measurement - so a document that names itself <c>.vim</c> is almost always about to be
    /// generated to a <c>.vim</c> path, which <c>lvai_generate_vi</c> and
    /// <c>lvai_convert_aixml_to_vi</c> now refuse outright. This checker never sees the output
    /// path, so <c>_name</c> is the only tell it has, and catching it here costs no LabVIEW at all.
    ///
    /// WHY IT IS ONLY A WARNING: <c>_name</c> does not decide the file name - <c>viPath</c> does -
    /// so a document with this name generated to an ordinary <c>.vi</c> is merely mislabelled, not
    /// broken. That is exactly what step 1 of the working route does, and turning it into an error
    /// would block the route this warning exists to point at.
    ///
    /// AND NOT REPAIRED, for the reason <c>timestampValueDiscarded</c> is not: rewriting the name
    /// to <c>.vi</c> would silently discard what the author meant. Report where the intent is the
    /// unknown; repair only where the type already decides the answer.
    /// </summary>
    private static void CheckMalleableName(XElement root, List<Finding> findings)
    {
        var name = (string?)root.Attribute("_name");
        if (name is null
            || !name.EndsWith(MalleableVi.Extension, StringComparison.OrdinalIgnoreCase))
            return;

        findings.Add(new Finding(Severity.Warning, "malleableNameDeclared",
            $"`_name` is \"{name}\", so this document describes a MALLEABLE VI. AIXML cannot "
            + "create a working one: LabVIEW decides malleability from the file extension at load "
            + "and then requires the VI to be inlined, which is a VI property AIXML cannot write. "
            + "Generating this to a .vim path yields execState 0 with every cheap check green, and "
            + "both lvai_generate_vi and lvai_convert_aixml_to_vi refuse such a path now. The route "
            + "that works: generate to an ordinary .vi, then pylv_extract, "
            + "scripts/pylv-make-malleable.py --apply, pylv_rebuild to the .vim. Nothing is changed "
            + "here - `_name` does not decide the file name, and rewriting it would discard what "
            + "you meant. docs/malleable-vis.md."));
    }

    /// <summary>
    /// uids inside LabVIEW's reserved panel-heap range. INFORMATIONAL ONLY, and the wording says
    /// why: a three-object probe with uid 10 logs twelve `non-reserved UID` DWarn entries every
    /// time, while two of this repository's own shipped helpers carry controls at uid 10 and 11 and
    /// log none - one of them 65 objects, force-regenerated. The rule is measured and incomplete,
    /// so this is a prompt to measure, never a defect claim.
    /// </summary>
    private static void CheckReservedRange(List<XElement> elements, List<Finding> findings)
    {
        var low = elements
            .Select(e => (string)e.Attribute("uid")!)
            .Where(uid => uid != Sentinel
                          && int.TryParse(uid, out var n) && n > 0 && n < ObservedReservedFloor)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (low.Count == 0) return;

        findings.Add(new Finding(Severity.Info, "uidInReservedRange",
            $"{low.Count} uid(s) below {ObservedReservedFloor} ({string.Join(", ", low.Take(8))}"
            + (low.Count > 8 ? ", ..." : "") + "). LabVIEW may log `trying to override with "
            + "non-reserved UID` for these and substitute its own numbers - harmless to the VI, but "
            + "it fills the DWarn log, which saturates at 200 lines - 100 events, which is what "
            + "`pylv_status` reports. Numbering above the ceiling, or "
            + "uid=\"0\" where nothing references the element, avoids it. NOT a defect: our own "
            + "helpers use low uids and log nothing, and why they differ is not established."));
    }

    internal sealed record Repair(string Code, string Message, string? Uid = null)
    {
        internal JsonObject ToJson() => new()
        {
            ["code"] = Code,
            ["uid"] = Uid,
            ["message"] = Message,
        };
    }

    internal sealed record Fixed(string Xml, List<Repair> Repairs, List<Finding> Remaining);

    /// <summary>
    /// Repairs what can be repaired UNAMBIGUOUSLY and reports the rest untouched.
    ///
    /// THE LINE BETWEEN THE TWO IS "do we know what the author meant", and it is drawn from
    /// measurement rather than taste:
    ///
    ///   - a duplicate <c>uid</c> that nothing references: give one of them a free number. Wire
    ///     names are ARBITRARY TOKENS - measured, `banana.value` validated and ran - so no net has
    ///     to change, and a <c>uid_parent</c> is the only thing that could point at it.
    ///   - a <c>uid</c> inside the reserved range: raise it and carry its <c>uid_parent</c>
    ///     references with it. Same argument.
    ///   - a DANGLING <c>uid_parent</c>: NOT repairable. We do not know which structure was meant,
    ///     and putting the element on <c>root</c> is precisely the damage LabVIEW already does
    ///     silently. Guessing here would turn a reported fault into a hidden one.
    ///   - a Ring default outside its <c>values</c>: NOT repairable. Which value was intended is
    ///     the author's intent, and clamping to the first one is a guess dressed as a fix.
    ///
    /// A duplicate that IS referenced by a <c>uid_parent</c> is also left alone: with two candidates
    /// carrying the same number there is no way to tell which one the child belongs to.
    /// </summary>
    internal static Fixed Fix(string xml, PanePolicy policy = PanePolicy.Authored)
    {
        var repairs = new List<Repair>();
        xml = AixmlShorthand.Expand(xml).Xml;   // repairs work on, and return, the full document

        XDocument document;
        try { document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace); }
        catch (XmlException) { return new Fixed(xml, repairs, Check(xml, policy)); }

        var root = document.Root;
        if (root is null) return new Fixed(xml, repairs, Check(xml, policy));

        // AN EXISTING VI KEEPS EVERY CONNECTOR-PANE FLAG - no repair below may touch one.
        var paneFlags = policy != PanePolicy.KeepAsIs;

        var withUid = root.DescendantsAndSelf()
                          .Where(e => (string?)e.Attribute("uid") is { Length: > 0 })
                          .ToList();

        // Which nets this document already mentions, grouped by the uid they name. The net is the
        // half after the colon in a `terminal:net` entry; `<uid>.<terminal>` is the convention every
        // generator follows, and the prefix is all that is needed to tell an unwired terminal from
        // one somebody is already reading.
        var netsByUid = root.DescendantsAndSelf()
            .SelectMany(e => new[] { (string?)e.Attribute("inputs"), (string?)e.Attribute("outputs") })
            .Where(list => list is { Length: > 0 })
            .SelectMany(list => list!.Split(','))
            .Select(entry => entry.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[1].Contains('.'))
            .Select(parts => parts[1])
            .Distinct(StringComparer.Ordinal)
            .GroupBy(net => net[..net.IndexOf('.')], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        // Numbering starts clear of everything already present, so a new number can never collide
        // with one the author chose - the same rule SymbolicUids uses, for the same reason.
        var highest = withUid
            .Select(e => int.TryParse((string)e.Attribute("uid")!, out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        var next = Math.Max(SafeUidBase, highest + 10);

        var parentCounts = root.DescendantsAndSelf()
            .Select(e => (string?)e.Attribute("uid_parent"))
            .Where(p => p is { Length: > 0 } && p != "root")
            .GroupBy(p => p!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pairsMoved = new HashSet<XElement>();
        var raised = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var element in withUid)
        {
            var uid = (string)element.Attribute("uid")!;
            if (uid == Sentinel) continue;          // may legally repeat; asks for no number

            var isDuplicate = !seen.Add(uid);
            var isLow = int.TryParse(uid, out var n) && n > 0 && n < ObservedReservedFloor;
            if (!isDuplicate && !isLow) continue;

            // A duplicate that something is nested inside cannot be told apart from its twin.
            if (isDuplicate && parentCounts.ContainsKey(uid))
            {
                continue;
            }

            var replacement = next.ToString();
            next += 10;

            element.SetAttributeValue("uid", replacement);

            // Only a UNIQUE uid may carry its children with it. For a duplicate we established
            // above that nothing references it, so there is nothing to carry.
            // `_id` ON A NODE is a uid too: the right border node of an In Place Element Structure
            // names its left partner with it, and left behind it named nothing (`no left Data Value
            // Reference Read / Write Element 6`, issue #291). A Tunnel's `_id` is `In1`, no uid.
            if (!isDuplicate) raised[uid] = replacement;
            if (!isDuplicate)
                foreach (var child in root.DescendantsAndSelf())
                {
                    if ((string?)child.Attribute("uid_parent") == uid)
                        child.SetAttributeValue("uid_parent", replacement);
                    if (child.Name.LocalName == "Node" && (string?)child.Attribute("_id") == uid
                        && !pairsMoved.Contains(child))
                    {
                        child.SetAttributeValue("_id", replacement);
                        pairsMoved.Add(child);   // a raised number may equal a later low one
                    }
                }

            repairs.Add(new Repair(
                isDuplicate ? "duplicateUid" : "uidInReservedRange",
                isDuplicate
                    ? $"uid \"{uid}\" was used twice and nothing was nested inside it, so this "
                      + $"element was renumbered to \"{replacement}\". No wire changed - a wire name "
                      + "is a token, not a reference to the uid."
                    : $"uid \"{uid}\" was inside LabVIEW's reserved range; raised to "
                      + $"\"{replacement}\", with its uid_parent and _id references carried along.",
                replacement));
        }
        AixmlTrailers.Rename(document, raised);

        // AN ENUM VALUE THAT IS A LABEL is repairable because the label names exactly one item -
        // there is nothing to guess. LabVIEW discards it and writes 0 (measured), so leaving it
        // alone means shipping the wrong constant with no error anywhere. An index OUT OF RANGE is
        // left alone: that is a number the author chose, and clamping it here would hide what
        // LabVIEW already does silently.
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Attribute("values") is not null) continue;
            if (EnumLabels(element) is not { Count: > 0 } labels) continue;
            if ((string?)element.Attribute("value") is not { Length: > 0 } value) continue;
            if (int.TryParse(value, out _)) continue;

            var match = labels.IndexOf(value);
            if (match < 0) continue;

            element.SetAttributeValue("value", match.ToString(CultureInfo.InvariantCulture));
            repairs.Add(new Repair("enumValueIsALabel",
                $"\"{element.Attribute("_name")?.Value ?? element.Name.LocalName}\" had "
                + $"value=\"{value}\", the LABEL of item {match}; set to \"{match}\". LabVIEW "
                + "discards a label and writes 0, with no error at validate, convert or run.",
                (string?)element.Attribute("uid")));
        }

        // A REQUIRED OUTPUT IS ALWAYS A MISTAKE, so this one is repairable where the input side is
        // not. An output terminal with no `connection` comes out required (measured), which makes
        // every CALLER that leaves it unwired non-executable - Error 1003, reported nowhere near
        // the VI that caused it. There is no intent to guess at: NI's style guide has no required
        // output, and `recommended` is what the rest of the toolchain writes.
        foreach (var indicator in root.DescendantsAndSelf()
                     .Where(_ => paneFlags)
                     .Where(e => e.Name.LocalName == "Indicator")
                     .Where(e => (string?)e.Attribute("conIdx") is { Length: > 0 })
                     .Where(e => (string?)e.Attribute("connection") is not { Length: > 0 }))
        {
            indicator.SetAttributeValue("connection", "recommended");
            repairs.Add(new Repair("outputTerminalDefaultsToRequired",
                $"Output \"{indicator.Attribute("_name")?.Value ?? "Indicator"}\" had no "
                + "`connection`, which LabVIEW reads as REQUIRED; set to \"recommended\". A "
                + "required output makes every caller that leaves it unwired non-executable.",
                (string?)indicator.Attribute("uid")));
        }

        // AN OUTPUT WRITTEN `required` ON PURPOSE IS THE SAME DEFECT, and it used to travel
        // through untouched because the pass above only looked for an ABSENT attribute. There is
        // still no intent to preserve: NI's style guide has no required output at all.
        foreach (var indicator in root.DescendantsAndSelf()
                     .Where(_ => paneFlags)
                     .Where(e => e.Name.LocalName == "Indicator")
                     .Where(e => (string?)e.Attribute("conIdx") is { Length: > 0 })
                     .Where(e => (string?)e.Attribute("connection") is { Length: > 0 } c
                                 && IsRequired(c)))
        {
            indicator.SetAttributeValue("connection", "recommended");
            repairs.Add(new Repair("outputTerminalIsRequired",
                $"Output \"{indicator.Attribute("_name")?.Value ?? "Indicator"}\" was "
                + "connection=\"required\"; set to \"recommended\". LabVIEW enforces the flag at "
                + "the call site, so a required output is Error 1003 in every caller that leaves "
                + "it unwired.", (string?)indicator.Attribute("uid")));
        }

        // A NEW VI's `error in` WITH NO `connection` BECOMES `required`, spelled out. A connection the
        // document STATES is the author's intent and stands (issue #294, 2026-12-24; until then a
        // `recommended` one was turned into `required` as well) - the check still warns. Narrow on
        // purpose - only a Control labelled exactly `error in`, a terminal WE named; a callee's
        // `error in (no error)` is not ours. The user's rule of 2026-10-31, which REPLACED the one
        // this repair enforced before (`recommended`, 2026-09-16): a required error input makes
        // every caller put the VI into the data flow. Only for a VI generated completely new - an
        // existing one keeps its flags, or the code that calls it stops running.
        foreach (var control in root.DescendantsAndSelf()
                     .Where(_ => policy == PanePolicy.NewVi)
                     .Where(e => e.Name.LocalName == "Control")
                     .Where(e => (string?)e.Attribute("conIdx") is { Length: > 0 })
                     .Where(e => IsHouseErrorIn(e.Attribute("_name")?.Value ?? ""))
                     .Where(e => (string?)e.Attribute("connection") is not { Length: > 0 }))
        {
            control.SetAttributeValue("connection", "required");
            repairs.Add(new Repair(ErrorInNotRequired,
                "`error in` had no `connection`; set to \"required\" - a VI generated completely "
                + "new makes its error input required, so every caller has to put it into the error "
                + "chain (the user's rule of 2026-10-31).",
                (string?)control.Attribute("uid")));
        }

        // A MISSING `value` ON AN INDICATOR OR A CONTROL IS REPAIRABLE, because the type decides
        // the literal and there is no intent to guess at: the value of either IS its default, and
        // TestTools.DefaultFor is the one table that knows what a path, a cluster or an array is
        // empty as. One with NO `type` is left alone - inventing a literal for an unknown
        // type is exactly the catch-all that produced `value="0"` on a path field.
        //
        // A `Constant` IS REPORTED AND NOT REPAIRED, and the asymmetry is the point. All three
        // kinds were measured refusing the document (2026-09-15), so the CHECK covers all three -
        // but on a Constant the literal is the DATA, not a default state. An author who left it off
        // may have meant 42; writing 0 produces a document that converts happily and computes the
        // wrong answer, which is strictly worse than the refusal it replaces. Same reasoning as
        // timestampValueDiscarded: report where the right value is unknowable, repair only where
        // the type already decides it.
        foreach (var terminal in root.DescendantsAndSelf()
                     .Where(e => e.Name.LocalName is "Indicator" or "Control")
                     .Where(e => e.Attribute("value") is null)
                     .Where(e => (string?)e.Attribute("type") is { Length: > 0 })
                     .ToList())
        {
            var kind = terminal.Name.LocalName;
            var type = (string)terminal.Attribute("type")!;
            var literal = Tools.TestTools.DefaultFor(type);
            terminal.SetAttributeValue("value", literal);
            repairs.Add(new Repair("indicatorWithoutValue",
                $"{kind} \"{terminal.Attribute("_name")?.Value ?? kind}\" had no "
                + $"`value`; set to \"{literal}\" for type {type}. Without it the closed schema "
                + "refuses the whole document and nothing is written.",
                (string?)terminal.Attribute("uid")));
        }

        // A MISSING NET ATTRIBUTE IS REPAIRED ONLY WHERE THE DOCUMENT DETERMINES IT, which is both
        // of the cases that can actually arise. Nothing references the element's uid: the terminal
        // is unwired and the spelling is the empty net, measured. Exactly one net does: that is the
        // net, and writing anything else would leave a reader dangling. SEVERAL nets naming one uid
        // is left alone and named - picking one would be a guess, and the same reasoning keeps the
        // repair off a Constant's `value`.
        foreach (var element in root.DescendantsAndSelf()
                     .Where(e => e.Name.LocalName is "Control" or "Constant" or "Indicator")
                     .ToList())
        {
            var attribute = element.Name.LocalName == "Indicator" ? "inputs" : "outputs";
            if (element.Attribute(attribute) is not null) continue;

            var uid = (string?)element.Attribute("uid");
            var nets = uid is { Length: > 0 }
                ? netsByUid.TryGetValue(uid, out var found) ? found : []
                : [];
            if (nets.Count > 1) continue;

            var net = nets.Count == 1 ? nets[0] : "";
            element.SetAttributeValue(attribute, $"value:{net}");
            repairs.Add(new Repair("terminalWithoutNetAttribute",
                $"{element.Name.LocalName} \"{element.Attribute("_name")?.Value ?? "terminal"}\" "
                + $"had no `{attribute}`; set to \"value:{net}\""
                + (net.Length == 0 ? " - the unwired spelling." : ".")
                + " Without it the closed schema refuses the whole document and nothing is written.",
                uid));
        }

        RepairShortPropertyNames(root, repairs);

        // NOTHING REPAIRED MEANS NOTHING RESERIALISED. Handing back a re-rendered document would
        // reformat a file that had no fault, and a caller comparing the two could not tell "clean"
        // from "rewritten". Caught by its own test rather than reasoned about.
        if (repairs.Count == 0) return new Fixed(xml, repairs, Check(xml, policy));

        var repaired = document.ToString(SaveOptions.DisableFormatting);
        return new Fixed(repaired, repairs, Check(repaired, policy));
    }

    /// <summary>How many findings of one code are written out in full before the rest are folded.</summary>
    internal const int FullFindingsPerCode = 3;

    /// <summary>
    /// The findings as written into an answer: the first <see cref="FullFindingsPerCode"/> of each
    /// code in full, the rest of that code folded into ONE entry that carries their count and
    /// uids. A CLD benchmark build (2026-11-19) named every tunnel of a Case Structure wrongly and
    /// got the same 300-character rule back 110 times, a 43 KB answer for one mistake. `errors`
    /// and `warnings` still count every finding. What is given up: the folded findings' own
    /// message texts (for most codes the same sentence with another value in it) - their uids
    /// stay, and a check of the corrected file names whatever is left.
    /// </summary>
    internal static JsonArray Collapsed(List<Finding> findings)
    {
        var array = new JsonArray();
        var seen = new Dictionary<(Severity, string), int>();
        var folded = new Dictionary<(Severity, string), JsonObject>();
        foreach (var finding in findings)
        {
            var key = (finding.Severity, finding.Code);
            var count = seen[key] = seen.GetValueOrDefault(key) + 1;
            if (count <= FullFindingsPerCode)
            {
                array.Add(finding.ToJson());
                continue;
            }
            if (!folded.TryGetValue(key, out var entry))
            {
                entry = new JsonObject
                {
                    ["severity"] = finding.Severity.ToString().ToLowerInvariant(),
                    ["code"] = finding.Code,
                    ["repeated"] = 0,
                    ["uids"] = new JsonArray(),
                    ["message"] = "",
                };
                folded[key] = entry;
                array.Add(entry);
            }
            entry["repeated"] = count - FullFindingsPerCode;
            if (finding.Uid is { } uid) entry["uids"]!.AsArray().Add(uid);
            entry["message"] = $"{count - FullFindingsPerCode} more `{finding.Code}` finding(s), the same rule " +
                               $"as the {FullFindingsPerCode} above, at the uids listed.";
        }
        return array;
    }

    /// <summary>The whole answer, ready to embed in a tool result.</summary>
    internal static JsonObject Summarise(List<Finding> findings)
    {
        var errors = findings.Count(f => f.Severity == Severity.Error);
        var warnings = findings.Count(f => f.Severity == Severity.Warning);

        return new JsonObject
        {
            ["ok"] = errors == 0,
            ["errors"] = errors,
            ["warnings"] = warnings,
            ["findings"] = Collapsed(findings),
            ["note"] = errors == 0 && warnings == 0
                ? "Nothing found. This checks ONLY what composing was measured not to check - "
                  + "duplicate uids, a uid_parent naming no element, a Ring default outside its "
                  + "values, an enum value that is a label or out of range, a connector-pane "
                  + "terminal with no `connection` (which LabVIEW "
                  + "reads as required), and Property/Invoke names no source knows. Wiring, "
                  + "terminal names, types, cycles and case "
                  + "completeness are left to the composer and LabVIEW: lvai_generate_vi, or "
                  + "lvai_convert_aixml_to_vi and its `executable`."
                : "These are the gaps composing does not cover; wiring, terminal names, types and "
                  + "structure completeness are left to the composer and LabVIEW.",
        };
    }
}
