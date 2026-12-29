using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// An override written with no LabVIEW and no project: the file route of lvai_create_override
/// (docs/af-override-tools.md).
///
/// WHAT NI's PROVIDER WRITES, read back from 47 overrides LabVIEW 2026 made on 2026-12-24: the
/// parent method's connector pane - pattern, slots, types, defaults, descriptions, execution
/// settings - with nothing from off the pane; the DYNAMIC class terminals, and only those, retyped to
/// the child and the parent class's name in their labels replaced by the child's; a Call Parent Class
/// Method wired terminal by terminal. An override of an INTERFACE method has no parent to call.
///
/// So the parent's own export is the template, and the composer writes it as the class's member.
/// The written VI is read back and every terminal compared with what was asked; a difference
/// takes everything back and LabVIEW's provider gets the call.
///
/// ONE DELIBERATE DIFFERENCE: in an interface override NI leaves <c>error in</c> and <c>error out</c>
/// unwired, which drops an incoming error. Here the error is wired through.
/// </summary>
internal static class OverrideFileRoute
{
    private const string ErrorType = "cluster{bool.status,int32.code,string.source}";

    /// <summary>The first uid written: lower ones fall into LabVIEW's reserved range.</summary>
    private const int FirstUid = 4200;

    internal sealed class Refused(string kind, string message) : Exception(message)
    {
        internal string Kind { get; } = kind;
    }

    /// <summary>What the parent method's member item says of it, for the child's.</summary>
    internal sealed record ParentItem(int Scope, int InvokeUsage);

    /// <summary>
    /// The written override's facts, or (null, kind, detail) when the call is LabVIEW's.
    /// </summary>
    internal static async Task<(JsonObject? Step, string? Kind, string? Detail)> CreateAsync(
        AfOverrideTools.CreatePlan plan, string? projectPath, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is null) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        var classPath = plan.ClassPath;
        var guard = await new OwnerMemoryGuard().CheckAsync(OwnerFile.Read(classPath), timeoutSeconds, ct);
        if (guard.Held) return (null, "ownerInMemory", guard.Reason);
        var memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (memory.Held.ContainsKey(plan.NewViPath))
            return (null, "viInMemory", $"LabVIEW still holds a VI '{plan.NewViPath}' in memory");

        var chain = OwnerMembershipFileRoute.OwnerChain(classPath);
        var parentChain = OwnerMembershipFileRoute.OwnerChain(plan.ParentClassPath);
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "overrides", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(work);
        string? backup = null;
        var written = false;
        try
        {
            var before = LvClass.Read(classPath);
            var (export, _, why) = await BackendRoute.ExportAsync(plan.ParentVi, "override-parent", timeoutSeconds, ct);
            if (export is null) return (null, "parentUnread", $"the parent method could not be read: {why}");
            var asked = Derive(export, chain, parentChain, Path.GetFileName(plan.NewViPath), plan.ParentIsInterface);

            // ---- 1. the VI
            var aixml = Path.Combine(work, "override.xml");
            await File.WriteAllTextAsync(aixml, asked.Aixml, new UTF8Encoding(false), ct);
            // AsyncLocal: set in this flow alone
            AixmlComposer.TargetProject.Value = projectPath ?? AixmlComposer.TargetProject.Value;
            AixmlComposer.ExtraSearch.Value = SearchFolders(plan, projectPath);
            if (DefaultIcon.RenderForComposer(plan.NewViPath, null, DefaultIcon.Kind.ClassMember, classPath, work) is { } icon)
                AixmlComposer.Icon.Value = (plan.NewViPath, icon.Png);
            var composed = await AixmlComposer.ComposeAsync(BackendRoute.Setup(), aixml, plan.NewViPath,
                [Path.GetDirectoryName(plan.NewViPath)!, Path.GetDirectoryName(classPath)!], timeoutSeconds, ct, strict: true);
            if (!composed.Written || !File.Exists(plan.NewViPath))
                return (null, composed.Refused ? "composerRefused" : "composeFailed", composed.Message);
            if (composed.Report.FirstOrDefault(Lossy) is { } lost) return (null, "notCarried", lost);

            var layout = JsonNode.Parse(await new DiagramLayoutTools().LayoutCoreAsync(plan.NewViPath, dryRun: false, verify: false,
                render: false, renderDirectory: null, timeoutSeconds, ct, route: "file", memory: memory)) as JsonObject;
            var (panel, panelKind, panelDetail) = await new DiagramCleanup().ArrangePanelInFileAsync(plan.NewViPath, timeoutSeconds, ct, memory);

            // ---- 2. read back, terminal by terminal
            var (again, _, unread) = await BackendRoute.ExportAsync(plan.NewViPath, "override-written", timeoutSeconds, ct);
            if (again is null) return (null, "verifyFailed", $"the written override could not be read: {unread}");
            var wrong = Compare(asked.Aixml, again);
            if (!ViFile.Owners(plan.NewViPath).SequenceEqual(chain, StringComparer.OrdinalIgnoreCase))
                wrong.Add($"it does not name {string.Join(":", chain)} as its owner");
            if (ClassTools.CompiledBlocks(plan.NewViPath) is { Count: > 0 } blocks)
                wrong.Add($"it carries compiled code ({string.Join(", ", blocks)})");
            if (wrong.Count > 0) return (null, "verifyFailed", string.Join("; ", wrong));

            // ---- 3. the class file
            var loaded = OwnerXmlEdit.Load(classPath);
            var item = ItemOf(OwnerXmlEdit.Load(plan.ParentClassPath).Content, Path.GetFileName(plan.ParentVi));
            var text = OwnerXmlEdit.AddOverride(loaded.Content, Path.GetFileName(plan.NewViPath),
                ClassMemberListing.Url(classPath, plan.NewViPath), asked.Reentrant, asked.Priority, item.InvokeUsage, item.Scope);
            XDocument.Parse(text);
            if ((backup = InPlaceEditTools.Backup(classPath, InPlaceEditTools.BackupFolder())) is null)
                return (null, "backupFailed", "the class file could not be backed up, so it was not written");
            await OwnerXmlEdit.WriteAsync(classPath, loaded with { Content = text }, ct);
            wrong = AccessorFileRoute.Verify(classPath, before, chain, [plan.NewViPath]);
            if (wrong.Count > 0) return (null, "verifyFailed", string.Join("; ", wrong));

            written = true;
            var laidOut = layout?["ok"]?.GetValue<bool>() == true && panel is not null;
            return (new JsonObject
            {
                ["step"] = "writeOverride", ["route"] = OwnerDescriptionTools.FileRoute,
                ["terminals"] = asked.Terminals, ["callsParent"] = !plan.ParentIsInterface,
                ["laidOut"] = laidOut,
                ["notLaidOut"] = laidOut ? null : layout?["ok"]?.GetValue<bool>() == true
                    ? $"panel: {panelKind}: {panelDetail}"
                    : $"diagram: {layout?["errorKind"]?.GetValue<string>()}: {layout?["message"]?.GetValue<string>()}",
                ["icon"] = composed.Report.Any(r => r.StartsWith(AixmlComposer.IconWrittenReport, StringComparison.Ordinal)),
                ["savedAs"] = SaveVersions.Of(plan.NewViPath), ["backupPath"] = backup, ["memoryCheck"] = guard.Check,
            }, null, null);
        }
        catch (Refused e) { return (null, e.Kind, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException
                                      or System.Xml.XmlException or InvalidDataException)
        {
            return (null, "fileRouteFailed", e.Message);
        }
        finally
        {
            if (!written)
            {
                // the VI is ours: PlanCreate refuses a call whose new path exists
                try { File.Delete(plan.NewViPath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (backup is not null)
                    try { File.Copy(backup, classPath, overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            try { Directory.Delete(work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A composer report that means something of the parent did not reach the override.</summary>
    internal static bool Lossy(string report) =>
        report.StartsWith("WARNING", StringComparison.Ordinal) || report.Contains(" not composed", StringComparison.Ordinal) ||
        report.StartsWith("typedefNotBound", StringComparison.Ordinal) || report.StartsWith("customControlNotComposed", StringComparison.Ordinal);

    /// <summary>Where the parent's own classes and typedefs are looked for, the parent's folder first.</summary>
    private static string[] SearchFolders(AfOverrideTools.CreatePlan plan, string? projectPath) =>
        [.. new[]
            {
                Path.GetDirectoryName(plan.ParentVi), Path.GetDirectoryName(plan.ParentClassPath),
                Path.GetDirectoryName(Path.GetDirectoryName(plan.ParentClassPath)),
                projectPath is { Length: > 0 } p ? Path.GetDirectoryName(Path.GetFullPath(p)) : null,
            }.OfType<string>().Concat(AixmlComposer.ExtraSearch.Value ?? []).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The scope and the accessor kind the parent's class lists for the method.</summary>
    internal static ParentItem ItemOf(string classXml, string member)
    {
        var item = XDocument.Parse(classXml).Descendants("Item").FirstOrDefault(i =>
            (string?)i.Attribute("Type") == "VI" && string.Equals((string?)i.Attribute("Name"), member, StringComparison.OrdinalIgnoreCase));
        int Of(string key, int otherwise) => int.TryParse(item?.Elements("Property")
            .FirstOrDefault(p => (string?)p.Attribute("Name") == key)?.Value, out var v) ? v : otherwise;
        return new ParentItem(Of("NI.LibItem.Scope", 1), Of("NI.ClassItem.InvokeUsage", 1));
    }

    // ------------------------------------------------------------------ the AIXML

    internal sealed record Derived(string Aixml, int Terminals, int Reentrant, int Priority);

    /// <summary>The trailers that describe the DIAGRAM or the panel's window, which the override has its own of - and
    /// `place`, handed on for the terminals alone.</summary>
    private static readonly string[] Dropped =
        ["place", "window", "linkcheck", "calllink", "dynout", "subvi", "subpanel", "pane", "booleans", "dynamic", "paneflags", "exec", "classes"];

    /// <summary>
    /// The parent's description, unless the parent is still a contract STUB: its text says "stub", and a
    /// stub is recognised by it, so the override was taken for one too (2026-12-25).
    /// </summary>
    internal static string DescriptionOf(string parent, IReadOnlyList<string> parentChain, string fileName) =>
        parent.TrimStart().StartsWith(BuildContract.StubDescriptionPrefix, StringComparison.Ordinal)
            ? Escape($"Override of {string.Join(":", parentChain.Append(fileName))}.") : parent;

    /// <summary>
    /// The override's AIXML from the parent's <paramref name="export"/>. Refuses a parent whose panel
    /// carries something only a trailer names that this does not hand on.
    /// </summary>
    internal static Derived Derive(string export, IReadOnlyList<string> chain, IReadOnlyList<string> parentChain,
                                   string fileName, bool interfaceMethod)
    {
        var doc = XDocument.Parse(export, LoadOptions.PreserveWhitespace);
        var root = doc.Root ?? throw new Refused("parentUnread", "the parent's export is empty");
        var child = Path.GetFileNameWithoutExtension(chain[^1]);
        var parent = Path.GetFileNameWithoutExtension(parentChain[^1]);
        var trailers = doc.Nodes().OfType<XProcessingInstruction>().Where(p => p.Target == "lvmcp")
            .Select(p => (Kind: Regex.Match(p.Data, "^\\w+").Value, Set: Settings(p.Data))).ToList();
        var on = root.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator" && e.Attribute("conIdx") is not null).ToList();
        if (on.Count == 0) throw new Refused("parentUnread", "the parent method exports no connector pane terminal");
        var uids = on.Select((e, i) => ((string)e.Attribute("uid")!, FirstUid + i * 10)).ToDictionary(p => p.Item1, p => p.Item2);
        // a typedef's trailer is written only for one that is missing or has drifted
        var labels = on.Select(e => Plain((string)e.Attribute("_name")!)).ToHashSet();
        if (trailers.FirstOrDefault(t => t.Kind == "typedef" && labels.Contains(t.Set.GetValueOrDefault("name", ""))).Set is { } drifted)
            throw new Refused("parentTypedef", $"the typedef of the parent's '{drifted["name"]}' is {drifted.GetValueOrDefault("status")}");
        if (trailers.FirstOrDefault(t => t.Kind != "typedef" && !Dropped.Contains(t.Kind) &&
                (!t.Set.TryGetValue("uid", out var u) || uids.ContainsKey(u))) is { Kind: { } odd })
            throw new Refused("parentTrailer", $"the parent's panel has something this route does not hand on ('{odd}')");

        var dispatch = on.Where(e => (string?)e.Attribute("connection") == "dynamic").ToHashSet();
        if (!dispatch.Any(e => e.Name.LocalName == "Control"))
            throw new Refused("parentMethodIsStatic", "the parent method has no dynamic dispatch input on its connector pane");

        var vi = new XElement("VI", new XAttribute("_name", string.Join("\\3A", chain.Append(fileName).Select(Escape))),
                              new XAttribute("description", DescriptionOf((string?)root.Attribute("description") ?? "", parentChain, fileName)));
        // `Dev in` of Dev.lvclass is `Mid in` in Mid.lvclass, whatever its case - LabVIEW's own renaming
        var rename = new Regex($@"(?<!\w){Regex.Escape(Escape(parent))}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        List<string> inputs = [], outputs = [];
        var call = FirstUid + on.Count * 10;
        foreach (var e in on)
        {
            var uid = uids[(string)e.Attribute("uid")!];
            var name = (string)e.Attribute("_name")!;
            var isIn = e.Name.LocalName == "Control";
            var copy = new XElement(e.Name, e.Attributes());
            foreach (var a in new[] { "uid_parent", "inputs", "outputs" }) copy.Attribute(a)?.Remove();
            copy.SetAttributeValue("uid", uid);
            if (dispatch.Contains(e)) copy.SetAttributeValue("_name", rename.Replace(name, Escape(child).Replace("$", "$$")));
            if (isIn) { inputs.Add($"{name}:{uid}.value"); copy.SetAttributeValue("outputs", $"value:{uid}.value"); }
            else { outputs.Add($"{name}:{call}.{name}"); copy.SetAttributeValue("inputs", $"value:{(interfaceMethod ? "" : $"{call}.{name}")}"); }
            vi.Add(copy);
        }
        if (interfaceMethod)
        {
            Through(e => dispatch.Contains(e));
            Through(e => (string?)e.Attribute("type") == ErrorType);
            vi.Add(new XElement("FreeLabel", new XAttribute("comment", "Implements the interface's method here"), new XAttribute("uid", call)));
        }
        else
        {
            vi.Add(new XElement("Node", new XAttribute("_name", "Call Parent Class Method"), new XAttribute("uid", call),
                new XAttribute("inputs", string.Join(',', inputs)), new XAttribute("outputs", string.Join(',', outputs))));
            vi.Add(new XElement("FreeLabel", new XAttribute("comment", "Runs the parent's method"), new XAttribute("uid", call + 1)));
        }

        // ---- the trailers, uids and names as written here
        var tail = new StringBuilder();
        void Trailer(string text) => tail.Append("<?lvmcp ").Append(text).Append("?>\n");
        IReadOnlyDictionary<string, string>? One(string kind) => trailers.FirstOrDefault(t => t.Kind == kind).Set;
        if (One("pane") is { } pane && pane.TryGetValue("pane", out var pattern)) Trailer($"pane=\"{pattern}\"");
        if (One("booleans") is { } booleans)
        {
            string Kept(string key) => string.Join('|', booleans.GetValueOrDefault(key, "").Split('|')
                .Where(n => labels.Any(k => n == k || n.StartsWith(k + ".", StringComparison.Ordinal))));
            Trailer($"booleans latched=\"{Attr(Kept("latched"))}\" switch=\"{Attr(Kept("switch"))}\"");
        }
        Trailer($"dynamic uids=\"{string.Join(',', dispatch.Select(e => uids[(string)e.Attribute("uid")!]))}\"");
        if (One("paneflags") is { } flags && flags.TryGetValue("paneflags", out var list))
            Trailer($"paneflags=\"{string.Join(',', list.Split(',').Select(OutputNotRequired))}\"");
        // the parent's terminals stand where they stand in the parent, at their size (a tab control's page is none of these)
        var places = trailers.Where(t => t.Kind == "place" && !t.Set.ContainsKey("page"))
            .SelectMany(t => t.Set.GetValueOrDefault("at", "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(p => (Entry: p, End: p.IndexOfAny(['.', ':'])))
            .Where(p => p.End > 0 && uids.ContainsKey(p.Entry[..p.End]))
            .Select(p => uids[p.Entry[..p.End]] + p.Entry[p.End..]).ToList();
        if (places.Count > 0) Trailer($"place at=\"{string.Join(' ', places)}\"");
        var exec = One("exec");
        if (exec is not null)
            Trailer("exec " + string.Join(' ', exec.Select(p => $"{p.Key}=\"{(p.Key == "InStBit4" ? interfaceMethod ? "0" : "1" : p.Value)}\"")));
        var classes = trailers.Where(t => t.Kind == "classes").ToDictionary(t => t.Set["uid"], t => t.Set["names"]);
        foreach (var e in on)
        {
            var uid = (string)e.Attribute("uid")!;
            if (dispatch.Contains(e)) Trailer($"classes uid=\"{uids[uid]}\" names=\"{Attr(string.Join(':', chain))}\"");
            else if (classes.TryGetValue(uid, out var names)) Trailer($"classes uid=\"{uids[uid]}\" names=\"{Attr(names)}\"");
        }
        int Exec(string key, int otherwise) => exec is not null && int.TryParse(exec.GetValueOrDefault(key), out var v) ? v : otherwise;
        return new Derived(vi.ToString(SaveOptions.None) + "\n" + tail, on.Count,
            (Exec("IsReentrant", 0) != 0 ? 0x1000000 : 0) | (Exec("PooledReentrancy", 0) != 0 ? 0x80 : 0), Exec("Priority", 1));

        void Through(Func<XElement, bool> which)
        {
            var from = on.FirstOrDefault(e => e.Name.LocalName == "Control" && which(e));
            var to = on.FirstOrDefault(e => e.Name.LocalName == "Indicator" && which(e));
            if (from is null || to is null) return;
            vi.Elements("Indicator").First(i => (string?)i.Attribute("uid") == uids[(string)to.Attribute("uid")!].ToString(System.Globalization.CultureInfo.InvariantCulture))
                .SetAttributeValue("inputs", $"value:{uids[(string)from.Attribute("uid")!]}.value");
        }
    }

    /// <summary>
    /// An OUTPUT (0x100) never is `required` (0x1000): LabVIEW's provider writes 8900 where a parent
    /// carried 9100, and leaves every other flag as the parent has it.
    /// </summary>
    private static string OutputNotRequired(string entry)
    {
        var at = entry.IndexOf(':');
        if (at < 0 || !int.TryParse(entry[(at + 1)..], System.Globalization.NumberStyles.HexNumber, null, out var f)) return entry;
        return (f & 0x1100) == 0x1100 ? $"{entry[..at]}:{(f & ~0x1000) | 0x800:X4}" : entry;
    }

    /// <summary>The attributes of a terminal the override must have as it was asked to.</summary>
    private static readonly string[] Compared =
        ["_name", "type", "value", "conIdx", "connection", "description", "ctl", "arrayctl", "ctlInside", "look", "palette", "buttonText", "show", "hide", "limits", "scale", "caption", "format", "visible", "disabled", "tipStrip", "style"];

    /// <summary>What differs between the AIXML asked for and the written VI's own export; empty when nothing does.</summary>
    internal static List<string> Compare(string asked, string written)
    {
        Dictionary<string, XElement> Terminals(string xml) => XDocument.Parse(xml).Root!.Descendants()
            .Where(e => e.Name.LocalName is "Control" or "Indicator" && e.Attribute("conIdx") is not null)
            .ToDictionary(e => e.Name.LocalName + (string)e.Attribute("conIdx")!);
        var (a, b) = (Terminals(asked), Terminals(written));
        var wrong = new List<string>();
        wrong.AddRange(a.Keys.Except(b.Keys).Concat(b.Keys.Except(a.Keys)).Select(k => $"terminal {k} is on one side only"));
        foreach (var (key, want) in a)
        {
            if (!b.TryGetValue(key, out var got)) continue;
            foreach (var at in Compared)
                if (((string?)want.Attribute(at) ?? "") is var w && ((string?)got.Attribute(at) ?? "") is var g && w != g)
                    wrong.Add($"{(string?)want.Attribute("_name")}: {at} reads '{g}', not '{w}'");
            var wired = (string?)got.Attribute(want.Name.LocalName == "Control" ? "outputs" : "inputs") is { } net && net is not ("" or "value:");
            var meant = (string?)want.Attribute("inputs") is not "value:";
            if (want.Name.LocalName == "Indicator" && wired != meant) wrong.Add($"{(string?)want.Attribute("_name")} is {(wired ? "" : "not ")}wired");
        }
        if (Pane(asked) != Pane(written)) wrong.Add($"the connector pane pattern reads {Pane(written)}, not {Pane(asked)}");
        return wrong;
        static string Pane(string xml) => Regex.Match(xml, "<\\?lvmcp pane=\"(\\d+)\"").Groups[1].Value;
    }

    private static Dictionary<string, string> Settings(string data) =>
        Regex.Matches(data, "(\\w+)=\"([^\"]*)\"").GroupBy(m => m.Groups[1].Value)
            .ToDictionary(g => g.Key, g => System.Net.WebUtility.HtmlDecode(g.First().Groups[2].Value));

    /// <summary>A name as AIXML writes it in an attribute.</summary>
    private static string Escape(string name) => name.Replace("\\", "\\5C").Replace(":", "\\3A").Replace(",", "\\2C");

    private static string Plain(string escaped) =>
        Regex.Replace(escaped, @"\\([0-9A-Fa-f]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    private static string Attr(string text) => System.Security.SecurityElement.Escape(text) ?? "";
}
