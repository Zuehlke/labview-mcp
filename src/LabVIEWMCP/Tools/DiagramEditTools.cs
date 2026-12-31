// ============================================================================================
// DiagramEditTools.cs - lvai_delete_node, lvai_insert_node (and, since 2026-12-22, the wire labels of
// lvai_set_wire_labels, since 2026-12-26 the control fonts of lvai_set_control_fonts, on the same
// route): edits of an EXISTING VI's
// block diagram written into the FILE with no LabVIEW - one node removed (its error chain closed
// on request), one subVI or primitive put into a wire - every other object, uid, position and
// wire kept. Before these, an edit of a diagram was a full regeneration (an AIXML edit) or a
// rebuild of the whole diagram (lvai_graft_diagram replaceDiagram): a gap report of 2026-12-14
// could neither put a subVI into a DQMH Main.vi's error chain nor take a loose call out of one.
// Measured against LabVIEW 2026's own saves: docs/in-place-edits.md §14 and §15.
// lvai_edit_vi (2026-12-27) writes a whole edited AIXML export into the original on the same route (section 17).
// ============================================================================================
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

[McpServerToolType]
internal sealed class DiagramEditTools
{
    internal const string DeleteScript = "pylv-delete-node.py";
    internal const string InsertScript = "pylv-insert-node.py";

    /// <summary>For tests: reads executability in place of LabVIEW (null: not measured).</summary>
    internal static Func<string, Task<ExecStateReading?>>? ReadExecState { get; set; }

    /// <summary>For tests: the LabVIEW processes running now, by pid.</summary>
    internal static Func<int[]>? LabViewPids { get; set; }

    private static int[] RunningLabViews() => LabViewPids is { } f
        ? f()
        : LabVIEWMcp.Infra.LabViewPresence.Processes().Select(p => p.Id).ToArray();

    // ================================================================== lvai_delete_node

    [McpServerTool(Name = "lvai_delete_node", Destructive = true, OpenWorld = true,
                   Title = "Delete one node of an existing VI in place")]
    [Description("""
        Edit: deletes ONE node - a subVI call or a primitive/property/invoke node - from the block
        diagram of an EXISTING VI, in the FILE with no LabVIEW: every other object keeps its uid,
        place and wires; panel, icon and typedef links stay; the pinned save version is kept.
        Name it by `nodeUid` (the uid an AIXML export, lvai_convert_vi_to_aixml, gives the Call or
        Node) or `nodeName` (a Call's target, qualified or by file name, or a Node's _name; several
        matches need `occurrence`). Any depth - inside case frames, loops, event cases. A structure
        is refused (`structureNotSupported`), so is a node it owns - Event Data Node, In Place
        border node, Feedback Node (`partOfStructure`) - and a node kind no stress sweep has
        loaded (`nodeKindNotMeasured`, docs/in-place-edits.md §14b). A linked Property/Invoke
        Node, reference constant or local is counted down on its control (`panelLinkCounted`).
        `bypass` keeps a chain closed: "auto" wires the source of every `X in` to every sink of its
        `X out` (`error in (no error)` with `error out`); or a JSON array of [input, output] pairs.
        Without it the node's sinks are left UNWIRED (`sinksLeftUnwired`) - a required input there
        breaks the VI. `deleteConstants` also removes constants that fed only this node
        (`constantsLeftUnwired` names them otherwise). Its link records go with it (`linksRemoved`).
        `dryRun` answers the plan and writes nothing. The edit is verified from the REBUILT file
        before it replaces the VI (`verified`); then `verify` reads executability over ActiveX
        (`execState`) - ok false when not executable, `backupPath` holds the file as it was; a VI
        LabVIEW cannot open afterwards is put back (`viDoesNotLoad`, `restored`).
        Refused for a VI LabVIEW holds in memory (`viInMemory`). docs/in-place-edits.md §14.
        """)]
    public async Task<string> DeleteNodeAsync(
        [Description("Absolute path to the .vi - it is saved in place")] string viPath,
        [Description("The node's uid, as an AIXML export of the VI writes it")] string? nodeUid = null,
        [Description("Or the node by name: a Call's target (qualified or file name), a Node's _name")]
        string? nodeName = null,
        [Description("Which of several nodes named nodeName, from 0 in the export's order")]
        int? occurrence = null,
        [Description("\"auto\", or a JSON array of [input, output] terminal pairs to wire around the node")]
        string? bypass = null,
        [Description("Also delete constants whose only wire fed this node (default false)")]
        bool deleteConstants = false,
        [Description("Answer the plan and write nothing (default false)")] bool dryRun = false,
        [Description("Read executability over ActiveX after the write (default true)")] bool verify = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 120,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            if (Target(viPath) is { } bad) return bad;
            var spec = new JsonObject();
            if (!string.IsNullOrWhiteSpace(nodeUid)) spec["uid"] = nodeUid.Trim();
            else if (!string.IsNullOrWhiteSpace(nodeName)) spec["name"] = nodeName.Trim();
            else return Json.Error("badArguments", "Name the node: `nodeUid` or `nodeName`.");
            if (occurrence is { } occ) spec["occurrence"] = occ;
            if (ParseBypass(bypass, out var problem) is { } b) spec["bypass"] = b;
            else if (problem is not null) return Json.Error("badArguments", problem);
            if (deleteConstants) spec["deleteConstants"] = true;
            return await EditAsync(Path.GetFullPath(viPath), DeleteScript, spec, [], dryRun, verify, timeoutSeconds, ct);
        });

    /// <summary>`bypass` as the script takes it, or null (with a problem when it was malformed).</summary>
    internal static JsonNode? ParseBypass(string? bypass, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(bypass)) return null;
        if (bypass.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        try
        {
            if (JsonNode.Parse(bypass) is JsonArray pairs && pairs.Count > 0 &&
                pairs.All(p => p is JsonArray { Count: 2 } pair && pair.All(t => t is JsonValue v && v.TryGetValue<string>(out _))))
                return pairs;
        }
        catch (JsonException) { }
        problem = "`bypass` is \"auto\" or a JSON array of [input, output] pairs, e.g. [[\"error in\",\"error out\"]].";
        return null;
    }

    // ================================================================== lvai_insert_node

    [McpServerTool(Name = "lvai_insert_node", Destructive = true, OpenWorld = true,
                   Title = "Insert a subVI or primitive into a wire of an existing VI in place")]
    [Description("""
        Edit: puts ONE subVI (`call`, an AIXML Call target: `Clear Errors.vi`, `Lib.lvlib:X.vi`)
        or primitive (`node`, its _name: `Increment`) into an existing WIRE of an EXISTING VI, in
        the FILE with no LabVIEW: the wire from `fromUid`/`fromTerminal` to `toUid`/`toTerminal`
        (uids and terminal names as an AIXML export of the VI writes them) is cut and runs
        through the node's `input` and `output` (default `error in`/`error out`). Every other
        object keeps its uid, place and wires; the pinned save version is kept. `toUid` may be
        left out on a wire with one sink, a terminal where the element has one wired terminal of
        that direction. The node is composed by the pylabview composer (a project-local subVI
        resolves through `projectPath`/`searchDirs`, as in lvai_generate_vi) and placed on the
        wire, its input level with the source; with no room between the ends it overlaps
        (`placed.room` false) - lay out with lvai_layout_diagram. Its other terminals stay
        unwired: a REQUIRED one breaks the VI. `dryRun` answers the plan and writes nothing. The
        edit is verified from the REBUILT file (`verified`); then `verify` reads executability
        over ActiveX (`execState`) - ok false when not executable, `backupPath` holds the file as
        it was; a VI LabVIEW cannot open afterwards is put back (`viDoesNotLoad`). Refused for a
        VI LabVIEW holds in memory (`viInMemory`). docs/in-place-edits.md §15.
        """)]
    public async Task<string> InsertNodeAsync(
        [Description("Absolute path to the .vi - it is saved in place")] string viPath,
        [Description("The wire's SOURCE element: its uid in an AIXML export of the VI")] string fromUid,
        [Description("The source's terminal name; omit when it has one wired output")] string? fromTerminal = null,
        [Description("The SINK element on that wire; omit when the wire has one sink")] string? toUid = null,
        [Description("The sink's terminal name; omit when it has one wired input on that wire")] string? toTerminal = null,
        [Description("A subVI to insert, as an AIXML Call target")] string? call = null,
        [Description("Or a primitive to insert, by its _name")] string? node = null,
        [Description("The inserted node's terminal the wire's source feeds (default 'error in')")] string? input = null,
        [Description("The inserted node's terminal that feeds the sink (default 'error out')")] string? output = null,
        [Description(ComposerSearch.ProjectPathDescription)] string? projectPath = null,
        [Description(ComposerSearch.SearchDirsDescription)] string? searchDirs = null,
        [Description("Answer the plan and write nothing (default false)")] bool dryRun = false,
        [Description("Read executability over ActiveX after the write (default true)")] bool verify = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 120,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            if (Target(viPath) is { } bad) return bad;
            if (string.IsNullOrWhiteSpace(fromUid)) return Json.Error("badArguments", "`fromUid` names the wire's source.");
            if (string.IsNullOrWhiteSpace(call) == string.IsNullOrWhiteSpace(node))
                return Json.Error("badArguments", "Name what to insert: `call` (a subVI) or `node` (a primitive), one of them.");
            var (folders, searchProblem) = ComposerSearch.Resolve(projectPath, searchDirs);
            if (searchProblem is not null) return Json.Error("badArguments", searchProblem, new { projectPath, searchDirs });
            var vi = Path.GetFullPath(viPath);

            static JsonObject End(string uid, string? terminal)
            {
                var o = new JsonObject { ["uid"] = uid.Trim() };
                if (!string.IsNullOrWhiteSpace(terminal)) o["terminal"] = terminal;
                return o;
            }
            var wire = new JsonObject { ["from"] = End(fromUid, fromTerminal) };
            if (!string.IsNullOrWhiteSpace(toUid)) wire["to"] = End(toUid, toTerminal);
            var spec = new JsonObject { ["wire"] = wire };
            if (!string.IsNullOrWhiteSpace(call)) spec["call"] = call.Trim(); else spec["node"] = node!.Trim();
            if (!string.IsNullOrWhiteSpace(input)) spec["input"] = input;
            if (!string.IsNullOrWhiteSpace(output)) spec["output"] = output;

            if (AixmlComposer.Locate(out var missing) is not { } setup)
                return Json.Error("notProvisioned", missing);
            // the composer's search, as lvai_generate_vi's: the VI's own folder first (the script
            // composes the node beside it), the caller's folders, the installation's project\ folder
            var args = AixmlComposer.DonorArgs(setup, vi, folders);
            return await EditAsync(vi, InsertScript, spec, args, dryRun, verify, timeoutSeconds, ct);
        });

    // ================================================================== lvai_set_wire_labels

    internal const string WireLabelsScript = "pylv-set-wire-labels.py";

    [McpServerTool(Name = "lvai_set_wire_labels", Destructive = true, OpenWorld = true,
                   Title = "Label the wires of an existing VI's block diagram")]
    [Description("""
        Edit: shows, changes or removes the LABELS ON WIRES of a VI's block diagram ("Boiler Data"
        on a shift-register wire), in the FILE with no LabVIEW: every object, uid, place and wire
        is kept, and the pinned save version.
        WITHOUT `labelsJson` it only reads: `wires`, each with `fromUid`, `fromTerminal`, `from`,
        `to`, the `label` it shows and `straightRun`, the px of its longest horizontal piece.
        A wire is named by its SOURCE: `labelsJson` is a JSON array of
        {"fromUid":"745","fromTerminal":"Boiler Data out","text":"Boiler Data"} (uids and terminal
        names as in `wires` or an AIXML export; the terminal may be left out where the element has
        one wired output). An empty `text` removes the label. ALL labels of a VI in ONE call: each
        keeps clear of the ones before it. The place is found by the tool - on the longest
        horizontal run, else just above, below or beside the wire (`onWire`); a label that would
        cover a node, a label or another wire is NOT written and its row says `noRoom`
        (`overlap` true writes it anyway).
        FEW AND SHORT: a wire is labelled only where a spec or the user asks for it, or where its
        data cannot be told from what stands at its ends (a long run out of a tunnel or shift
        register). One to three words, 24 characters at most; once per diagram. A label that
        repeats a control, constant or by-name row at an end of the wire, or a label the diagram
        has already, is not written: `needless`.
        RUN IT LAST on a new VI; an edit of its export keeps the labels, lvai_layout_diagram's file route
        keeps them and puts them back on their wires. `dryRun` answers the plan. Verified from the
        REBUILT file (`verified`), then `execState`; `backupPath` holds the file as it was. Refused
        for a VI LabVIEW holds in memory (`viInMemory`). docs/diagram-comments.md, "Wire labels".
        """)]
    public async Task<string> SetWireLabelsAsync(
        [Description("Absolute path to the .vi - it is saved in place")] string viPath,
        [Description("JSON array of {\"fromUid\",\"fromTerminal\",\"text\"}; omit to list the VI's wires")]
        string? labelsJson = null,
        [Description("Write a label also where it covers something or is needless (default false)")] bool overlap = false,
        [Description("Answer the plan and write nothing (default false)")] bool dryRun = false,
        [Description("Read executability over ActiveX after the write (default true)")] bool verify = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 120,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            if (Target(viPath) is { } bad) return bad;
            var labels = ParseWireLabels(labelsJson, out var problem);
            if (problem is not null) return Json.Error("badArguments", problem);
            var spec = new JsonObject();
            if (labels is not null) spec["labels"] = labels;
            if (overlap) spec["overlap"] = true;
            return await EditAsync(Path.GetFullPath(viPath), WireLabelsScript, spec, [], dryRun || labels is null,
                                   verify, timeoutSeconds, ct);
        });

    /// <summary>`labelsJson` as the script takes it; null for an empty argument (list the wires).</summary>
    internal static JsonArray? ParseWireLabels(string? json, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(json)) return null;
        const string shape = "`labelsJson` is a JSON array of {\"fromUid\",\"fromTerminal\",\"text\"}, e.g. " +
                             "[{\"fromUid\":\"745\",\"fromTerminal\":\"Boiler Data out\",\"text\":\"Boiler Data\"}].";
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(json); }
        catch (JsonException x) { problem = shape + " " + x.Message; return null; }
        if (parsed is not JsonArray { Count: > 0 } rows) { problem = shape; return null; }
        var labels = new JsonArray();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not JsonObject row) { problem = $"labelsJson[{i}] is no object. " + shape; return null; }
            if (row.Select(p => p.Key).FirstOrDefault(k => k is not ("fromUid" or "fromTerminal" or "text")) is { } unknown)
            { problem = $"labelsJson[{i}] has an unknown key '{unknown}'. " + shape; return null; }
            string? Text(string key) => row[key] is JsonValue v
                ? v.GetValueKind() is JsonValueKind.String ? v.GetValue<string>()
                  : v.GetValueKind() is JsonValueKind.Number ? v.ToJsonString() : null
                : null;
            if (Text("fromUid") is not { Length: > 0 } uid) { problem = $"labelsJson[{i}] names no `fromUid`. " + shape; return null; }
            if (Text("text") is not { } text) { problem = $"labelsJson[{i}] has no `text` (empty removes the label). " + shape; return null; }
            var from = new JsonObject { ["uid"] = uid.Trim() };
            if (Text("fromTerminal") is { Length: > 0 } terminal) from["terminal"] = terminal;
            labels.Add(new JsonObject { ["from"] = from, ["text"] = text });
        }
        return labels;
    }

    // ================================================================== lvai_edit_vi

    internal const string EditScript = "pylv-edit-vi.py";

    /// <summary>What a regeneration loses, said on every answer that made one.</summary>
    internal const string RegeneratedNote =
        "REGENERATED, because the edit could not be written into the original (`notPatched` says why): the front " +
        "panel's arrangement, colours, decorations and what else an export does not carry are the generator's now, " +
        "and the diagram was laid out anew. `backupPath` holds the file as it was.";

    [McpServerTool(Name = "lvai_edit_vi", Destructive = true, OpenWorld = true,
                   Title = "Write an edited AIXML export into the original VI")]
    [Description("""
        Edit: changes an EXISTING VI from its edited AIXML export, and only what was edited. Export
        with lvai_convert_vi_to_aixml, change that document (add, remove or rewire elements, change
        values, comments, descriptions), pass it here. KEEP EVERY uid of the export as it is and
        give new elements uids of their own: the documents are compared by uid. Export afresh
        before every edit.
        The difference is written into the FILE with no LabVIEW: everything not edited keeps its
        uid, place, look and wires; panel, icon, connector pane and save version stay. A VI
        the composer cannot build as a whole is edited all the same, when the CHANGED part composes.
        Several changes go into ONE call, and only the final state counts: a control goes together with the
        event case that handles it. Cases of a Case or Event Structure are added, removed and given
        another selector; a tunnel goes with its element in every case. New code may name existing
        controls (`link=`, `element=`).
        What cannot be written that way - a pane terminal or typedef control taken off, a terminal's type
        or pane slot - is named in `notPatched`, all of it at once, and the VI is REGENERATED from
        the document, as lvai_generate_vi does (`route: "regenerated"`; panel arrangement and
        layout are lost). `regenerate: false` writes nothing then: use it wherever the panel or
        the diagram's look must survive, and decide on the refusal.
        `route: "patched"`: verified from the REBUILT file against the document (`verified`), then
        executability is read (`execState`); ok false when not executable. `backupPath` holds the
        file as it was; a VI LabVIEW cannot open afterwards is put back (`viDoesNotLoad`).
        `dryRun` answers the plan and writes nothing. Refused for a VI LabVIEW holds in memory
        (`viInMemory`). docs/in-place-edits.md section 17.
        """)]
    public async Task<string> EditViAsync(
        [Description("Absolute path to the .vi - it is saved in place")] string viPath,
        [Description("Absolute path to the VI's own AIXML export with the changes made in it")] string aiXmlFilePath,
        [Description("Regenerate the VI when the edit cannot be written into the original (default true)")]
        bool regenerate = true,
        [Description(ComposerSearch.ProjectPathDescription)] string? projectPath = null,
        [Description(ComposerSearch.SearchDirsDescription)] string? searchDirs = null,
        [Description("Answer the plan and write nothing (default false)")] bool dryRun = false,
        [Description("Read executability over ActiveX after the write (default true)")] bool verify = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 180,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            if (Target(viPath) is { } bad) return bad;
            if (string.IsNullOrWhiteSpace(aiXmlFilePath) || !Path.IsPathFullyQualified(aiXmlFilePath))
                return Json.Error("badArguments", "`aiXmlFilePath` is an absolute path to the edited export.", new { aiXmlFilePath });
            if (!File.Exists(aiXmlFilePath))
                return Json.Error("aixmlNotFound", $"There is no file at '{aiXmlFilePath}'. Export the VI there with " +
                                  "lvai_convert_vi_to_aixml, change that document, then call again.", new { aiXmlFilePath });
            var (folders, searchProblem) = ComposerSearch.Resolve(projectPath, searchDirs);
            if (searchProblem is not null) return Json.Error("badArguments", searchProblem, new { projectPath, searchDirs });
            if (AixmlComposer.Locate(out var missing) is not { } setup) return Json.Error("notProvisioned", missing);
            var vi = Path.GetFullPath(viPath);

            var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "edit-vi", Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(work);
            try
            {
                // never the export cache: an NI export of an installation VI has other uids
                var was = Path.Combine(work, "was.xml");
                var read = await AixmlComposer.ReadAsync(setup, vi, was, timeoutSeconds, ct);
                if (!read.Written)
                    return Json.Error("extractFailed", "The VI could not be read; nothing was written. " + read.Message, new { viPath = vi });

                // NOT AixmlTools.Repaired: it renumbers low uids, which are the export's own
                var now = SymbolicUids.Prepare(AixmlShorthand.ExpandedPath(aiXmlFilePath)).PathForLabview;
                if (NewFaults(was, now) is { } faults)
                    return Json.Error("check", "The edit puts a fault into the document that LabVIEW would accept in silence, so " +
                                      "nothing was written.", new { viPath = vi, check = faults });

                var args = AixmlComposer.DonorArgs(setup, vi, folders);
                var spec = new JsonObject { ["was"] = was, ["now"] = now };
                var answer = await EditAsync(vi, EditScript, spec, args, dryRun, verify, timeoutSeconds, ct);
                if (JsonNode.Parse(answer) is not JsonObject o) return answer;
                foreach (var key in new[] { "fresh", "unchanged" }) o.Remove(key);
                if (o["route"] is not null) o["route"] = "patched";
                if (!NotPatched(o)) return Json.Document(o);

                var why = new JsonObject { ["kind"] = o["errorKind"]?.DeepClone(), ["reason"] = o["error"]?.DeepClone() };
                if (o["detail"]?["missing"] is { } diff) why["differences"] = diff.DeepClone();
                if (!regenerate || dryRun)
                {
                    o["notPatched"] = why;
                    o["note"] = dryRun && regenerate
                        ? "The plan: this edit cannot be written into the original, so without dryRun the VI would be REGENERATED."
                        : "Nothing was written. With `regenerate` true the VI is regenerated from the document, which loses the " +
                          "panel's arrangement and the diagram's layout.";
                    return Json.Document(o);
                }

                var backup = InPlaceEditTools.Backup(vi);
                if (backup is null)
                    return Json.Error("backupFailed", "The edit cannot be written into the original, and no backup could be made, so the " +
                                      "VI was not regenerated either. Nothing was written.", new { viPath = vi, notPatched = why });
                var generated = await new BulkTools().GenerateViToolAsync(aiXmlFilePath, vi, timeoutSeconds: timeoutSeconds, ct: ct,
                                                                          projectPath: projectPath, searchDirs: searchDirs);
                if (JsonNode.Parse(generated) is not JsonObject g) return generated;
                g["notPatched"] = why;
                if (File.ReadAllBytes(vi).AsSpan().SequenceEqual(File.ReadAllBytes(backup)))
                    g["route"] = "none";
                else
                {
                    g["route"] = "regenerated";
                    g["backupPath"] = backup;
                    g["regeneratedNote"] = RegeneratedNote;
                }
                return Json.Document(g);
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        });

    /// <summary>
    /// Whether an answer says the edit itself was not possible, so that a regeneration is the way left. Not after a VI
    /// that is held, unreadable or could not be written, and not once the edited file was in place: broken is a result.
    /// </summary>
    internal static bool NotPatched(JsonObject answer) =>
        answer["ok"]?.GetValue<bool>() != true && answer["saved"] is null && answer["errorKind"]?.GetValue<string>() is { } kind
        && kind is not ("viInMemory" or "notProvisioned" or "noScriptsDirectory" or "extractFailed" or "writeFailed" or "nothingChanged");

    /// <summary>The check of the edited document when it finds errors the VI's own export does not have.</summary>
    internal static JsonObject? NewFaults(string wasPath, string nowPath)
    {
        var after = AixmlTools.PreCheck(nowPath, AixmlCheck.PanePolicy.KeepAsIs);
        var errors = after?["errors"]?.GetValue<int>() ?? 0;
        return errors > 0 && errors > (AixmlTools.PreCheck(wasPath, AixmlCheck.PanePolicy.KeepAsIs)?["errors"]?.GetValue<int>() ?? 0)
            ? after : null;
    }

    // ================================================================== lvai_set_control_fonts

    internal const string ControlFontsScript = "pylv-set-control-fonts.py";

    [McpServerTool(Name = "lvai_set_control_fonts", Destructive = true, OpenWorld = true,
                   Title = "Set the font of front-panel controls of an existing VI")]
    [Description("""
        Edit: sets FONT SIZE, bold, italic, underline, strikeout, font name, text colour and
        alignment of front-panel controls and indicators, in the FILE with no LabVIEW: nothing is
        regenerated, the pinned save version is kept.
        WITHOUT `fontsJson` it only reads: `controls`, each with the font of its `text`, `label`
        and `caption`.
        `fontsJson` is a JSON array of {"control":"Message","part":"text","size":20,"bold":true,
        "align":"center"}; keys: size, bold, italic, underline, strikeout, name, color "#RRGGBB",
        align left|center|right. `part` is "text" (default: the value, item or button text),
        "label" or "caption". `control` is a label or `Cluster.Element`; an array's text is its
        element's. A key left out stays as it is. ALL controls of a VI in ONE call; an unknown
        label writes nothing (`controlNotFound`, with the panel's labels).
        A text taller than its box makes the control grow downwards as in LabVIEW (`grewBy`, px);
        neighbours are not moved. `dryRun` answers the plan. RUN IT LAST: an AIXML regeneration
        carries no fonts. Verified from the REBUILT file (`verified`), then `execState`;
        `backupPath` holds the file as it was. Refused for a VI LabVIEW holds in memory
        (`viInMemory`). docs/control-fonts.md.
        """)]
    public async Task<string> SetControlFontsAsync(
        [Description("Absolute path to the .vi - it is saved in place")] string viPath,
        [Description("JSON array of {\"control\",\"part\",\"size\",\"bold\",\"align\",...}; omit to list the panel's fonts")]
        string? fontsJson = null,
        [Description("Answer the plan and write nothing (default false)")] bool dryRun = false,
        [Description("Read executability over ActiveX after the write (default true)")] bool verify = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 120,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            if (Target(viPath) is { } bad) return bad;
            var fonts = ParseFonts(fontsJson, out var problem);
            if (problem is not null) return Json.Error("badArguments", problem);
            var spec = new JsonObject();
            if (fonts is not null) spec["fonts"] = fonts;
            return await EditAsync(Path.GetFullPath(viPath), ControlFontsScript, spec, [], dryRun || fonts is null,
                                   verify, timeoutSeconds, ct);
        });

    /// <summary>`fontsJson` checked key by key; null for an empty argument (list the fonts).</summary>
    internal static JsonArray? ParseFonts(string? json, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(json)) return null;
        const string shape = "`fontsJson` is a JSON array, e.g. [{\"control\":\"Message\",\"size\":20,\"bold\":true}].";
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(json); }
        catch (JsonException x) { problem = shape + " " + x.Message; return null; }
        if (parsed is not JsonArray { Count: > 0 } rows) { problem = shape; return null; }
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not JsonObject row) { problem = $"fontsJson[{i}] is no object. " + shape; return null; }
            foreach (var (key, value) in row)
            {
                var kind = value?.GetValueKind();
                var text = kind is JsonValueKind.String ? value!.GetValue<string>() : null;
                var wanted = key switch
                {
                    "control" or "name" => string.IsNullOrWhiteSpace(text) ? "a text" : null,
                    "part" => text is "text" or "label" or "caption" ? null : "\"text\", \"label\" or \"caption\"",
                    "align" => text is "left" or "center" or "right" ? null : "\"left\", \"center\" or \"right\"",
                    "color" => text is not null && System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9A-Fa-f]{6}$") ? null : "\"#RRGGBB\"",
                    "size" => kind is JsonValueKind.Number && value!.AsValue().TryGetValue<int>(out var size) && size is >= 4 and <= 200
                        ? null : "a whole number from 4 to 200",
                    "bold" or "italic" or "underline" or "strikeout" => kind is JsonValueKind.True or JsonValueKind.False ? null : "true or false",
                    _ => "no key of this tool; the keys are control, part, size, bold, italic, underline, strikeout, name, color, align",
                };
                if (wanted is not null) { problem = $"fontsJson[{i}] \"{key}\": {wanted}. " + shape; return null; }
            }
            if (row["control"] is null) { problem = $"fontsJson[{i}] names no `control`. " + shape; return null; }
            if (row.All(p => p.Key is "control" or "part")) { problem = $"fontsJson[{i}] sets nothing. " + shape; return null; }
        }
        return (JsonArray)rows.DeepClone();
    }

    // ================================================================== the shared file route

    private static string? Target(string? viPath)
    {
        if (string.IsNullOrWhiteSpace(viPath) || !Path.IsPathFullyQualified(viPath))
            return Json.Error("badArguments", "`viPath` is an absolute path to a .vi.", new { viPath });
        if (!File.Exists(viPath)) return Json.Error("badArguments", $"No file at viPath '{viPath}'.");
        return Path.GetExtension(viPath).ToLowerInvariant() is ".vi" or ".vit"
            ? null
            : Json.Error("badArguments", $"The file route edits .vi and .vit files, not {Path.GetExtension(viPath)}.", new { viPath });
    }

    /// <summary>
    /// Extract, run the script, strip compiled code, rebuild beside, CHECK the rebuilt file's own
    /// reading, then back up and replace the VI and read its executability. Nothing is written
    /// unless the rebuilt file holds what the script's answer says.
    /// <paramref name="from"/>: the file that is edited where it is not <paramref name="vi"/> itself -
    /// lvai_graft_diagram edits the supplied VI INTO another path, which need not exist.
    /// </summary>
    internal async Task<string> EditAsync(string vi, string script, JsonObject spec, IReadOnlyList<string> extraArgs,
                                         bool dryRun, bool verify, int timeoutSeconds, CancellationToken ct,
                                         string? from = null)
    {
        if (PyLabview.Locate() is not { } bundle) return Json.Error("notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts)
            return Json.Error("noScriptsDirectory", "The scripts folder next to the exe is missing.");
        var memory = StaleInMemoryGuard.Reading.Unknown;
        if (!dryRun)
        {
            // a file LabVIEW holds would be served from memory, and its next save would undo this
            memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
            if (memory.Held.TryGetValue(vi, out var where))
                return Json.Error("viInMemory",
                    $"LabVIEW holds the VI in memory ({where.Context} instance" + (where.Modified ? ", with UNSAVED changes" : "") +
                    "), so a file edit would be served from its copy and undone by its next save. Close it - for a project " +
                    "member, lvai_close_active_project - and call again. Nothing was written.",
                    new { viPath = vi });
        }

        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "diagram-edit", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var py = new PyLabviewTools();
            var extract = JsonNode.Parse(await py.ExtractAsync(from ?? vi, Path.Combine(work, "in"), annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml))
                return Json.Error("extractFailed", "pylabview could not read the VI; nothing was written.", new { viPath = vi });
            var specFile = Path.Combine(work, "spec.json");
            await File.WriteAllTextAsync(specFile, spec.ToJsonString(), ct);

            List<string> Args(params string[] head) => [.. head, mainXml, specFile, vi, .. extraArgs];
            var run = await BulkTools.RunScriptAsync(bundle, scripts, script,
                dryRun ? Args("--list") : Args(), dryRun ? "plan" : "edit", timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() is not 0)
            {
                var (_, kind, detail) = InPlaceEditTools.ScriptRefusal(run["stderr"]?.GetValue<string>());
                return Json.Error(kind ?? "scriptFailed", (detail ?? "the edit script failed").TrimEnd('.') + ". Nothing was written.",
                                  new { viPath = vi });
            }
            var done = JsonNode.Parse(run["stdout"]?.GetValue<string>() ?? "{}")!.AsObject();
            if (dryRun)
            {
                done["ok"] = true;
                done["dryRun"] = true;
                done["viPath"] = vi;
                done["note"] = "The plan only - nothing was written.";
                return Json.Document(done);
            }

            if (done["nothingWritten"]?.GetValue<bool>() == true)      // lvai_swap_subvis: a name is not there
            {
                done["ok"] = false;
                done["saved"] = false;
                return Json.Document(done);
            }

            if (done["unchanged"]?.GetValue<bool>() == true)
            {
                done["ok"] = false;
                done["errorKind"] = "nothingChanged";
                done["saved"] = false;
                done["viPath"] = vi;
                done["note"] = script == EditScript
                    ? "The document says what the VI holds already, so the file is untouched."
                    : "No label could be written (read each row), so the file is untouched.";
                return Json.Document(done);
            }

            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [Path.GetDirectoryName(mainXml)!, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
            if (strip["exitCode"]?.GetValue<int>() is not 0)
                return Json.Error("writeFailed", "Stripping compiled code failed; nothing was written.",
                                  new { viPath = vi, step = strip.DeepClone() });
            var rebuilt = Path.Combine(work, "rebuilt" + Path.GetExtension(vi));
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return Json.Error("writeFailed", "The rebuild failed; the file is untouched.",
                                  new { viPath = vi, rebuild = rebuild?.DeepClone() });

            // ---- the verdict, from the REBUILT file read back, before it replaces the VI
            var check = JsonNode.Parse(await py.ExtractAsync(rebuilt, Path.Combine(work, "out"), annotate: false, timeoutSeconds, ct));
            var checkXml = check?["mainXml"]?.GetValue<string>();
            var answerFile = Path.Combine(work, "answer.json");
            await File.WriteAllTextAsync(answerFile, done.ToJsonString(), ct);
            var checkRun = checkXml is null ? null : await BulkTools.RunScriptAsync(bundle, scripts, script,
                ["--check", checkXml, answerFile, vi], "check", timeoutSeconds, ct);
            JsonNode? verdict = null;
            try { verdict = checkRun?["exitCode"]?.GetValue<int>() is 0 ? JsonNode.Parse(checkRun["stdout"]!.GetValue<string>()) : null; }
            catch (JsonException) { }
            if (verdict is null)      // the check did not run to its end: that says nothing about the VI, so say so
                return Json.Error("checkFailed",
                    "The check of the rebuilt VI failed itself, so nothing was written; the file is untouched. " +
                    (checkRun?["stderr"]?.GetValue<string>().Trim() is { Length: > 0 } e ? e[^Math.Min(e.Length, 400)..] : "No detail."),
                    new { viPath = vi, edit = done.DeepClone() });
            if (verdict["verified"]?.GetValue<bool>() != true)
                return Json.Error("notVerified",
                    "The rebuilt VI does not hold what the edit says, so it was NOT written; the file is untouched.",
                    new { viPath = vi, missing = verdict["missing"]?.DeepClone(), edit = done.DeepClone() });

            var backup = File.Exists(vi) ? InPlaceEditTools.Backup(vi) : null;
            Directory.CreateDirectory(Path.GetDirectoryName(vi)!);
            if (await StaleInMemoryGuard.WriteUnlessHeldAsync(vi, memory, () => File.Copy(rebuilt, vi, overwrite: true),
                                                              timeoutSeconds, ct) is { } loaded)
                return Json.Error("viInMemory", StaleInMemoryGuard.LoadedMeanwhile(loaded) + ". Close it or its project, then call again.",
                                  new { viPath = vi });

            done["viPath"] = vi;
            done["saved"] = true;
            done["verified"] = true;
            foreach (var key in new[] { "callTargets", "diagramSubVis" })
                if (verdict[key] is { } read) done[key] = read.DeepClone();
            done["route"] = "file";
            done["backupPath"] = backup;
            done["savedAs"] = SaveVersions.Of(vi);
            var ok = true;
            if (verify)
            {
                var before = RunningLabViews();
                var reading = ReadExecState is { } read
                    ? await read(vi)
                    : await new ExecStateTools().ReadAsync(vi, timeoutSeconds, ct);
                var gone = reading is null ? before.Except(RunningLabViews()).ToArray() : [];
                if (gone.Length > 0)
                {
                    // LabVIEW ran when the check began and is gone after it: loading the edited VI
                    // ended it. Measured 2026-12-15 - a dynamic dispatch call inserted without its
                    // DyOM record made LabVIEW vanish with no dump and no log line, and this answer
                    // said ok with execState null.
                    ok = false;
                    done["errorKind"] = "labviewVanished";
                    done["labviewPidsGone"] = new JsonArray(gone.Select(p => (JsonNode?)p).ToArray());
                }
                done["execState"] = reading?.State;
                done["executable"] = reading is null or { CouldNotOpen: true } ? null : !reading.Broken;
                if (reading is { CouldNotOpen: true })
                {
                    // -1: no reference to the VI could be opened. Right after a write that is LabVIEW
                    // refusing to LOAD it - issue #254, "Could not load block diagram" - and this
                    // answer said ok and executable true. A file that does not load is no result, so
                    // the one before it goes back.
                    ok = false;
                    done["errorKind"] = "viDoesNotLoad";
                    done["openError"] = reading.OpenError;
                    if (backup is not null)         // null: no backup could be made
                    {
                        File.Copy(backup, vi, overwrite: true);
                        done["saved"] = false;
                        done["restored"] = true;
                        done["savedAs"] = SaveVersions.Of(vi);
                    }
                }
                if (reading is { Broken: true })
                {
                    ok = false;
                    done["linkerErrors"] = reading.LinkerErrors;
                    done["errors"] = ExecStateTools.ErrorsNode(reading);
                }
                if (reading is null && gone.Length == 0)
                    done["execStateNote"] = "Executability could not be read (is LabVIEW running?).";
            }
            done["ok"] = ok;
            done["note"] = ok
                ? (done["execStateNote"] is null ? "" : "NOT CHECKED IN LabVIEW (`execStateNote`): whether it is executable is open. ") +
                  "Written into the file with no LabVIEW: every other object kept its uid, place and wires; the " +
                  "save version is kept. LabVIEW's next save renumbers the heap types and may redraw the new wires."
                : done["restored"] is not null
                    ? "NOT KEPT: LabVIEW could not open the edited VI (`openError`), so the file as it was is back in " +
                      "place. Open the VI with lvai_exec_state: where it does not open UNEDITED either - saved by a " +
                      "newer LabVIEW than the running one - the reading says nothing about this edit, and `verify` " +
                      "false makes it without the check."
                : done["errorKind"]?.GetValue<string>() == "viDoesNotLoad"
                    ? "Written, and LabVIEW could not open the VI (`openError`). No backup could be made, so the " +
                      "edited file is in place."
                : done["errorKind"] is not null
                    ? "Written, and LabVIEW ENDED while it loaded the edited VI to check it - put `backupPath` back " +
                      "over the VI before LabVIEW opens it again, and read pylv_status labviewHealth."
                    : "Written, but LabVIEW reads the VI as NOT executable - `errors` says why (an input left unwired?). " +
                      "`backupPath` is the file as it was.";
            return Json.Document(done);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return Json.Error("writeFailed", e.Message, new { viPath = vi });
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
