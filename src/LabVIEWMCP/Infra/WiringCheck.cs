using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// Does a VI carry the WIRING its plan says it should? lvai_check_wiring (issues #280 and #281).
///
/// A VI can load, run and pass its contract with the wrong dataflow: two DBL sources exchanged on a
/// Subtract keep the pane intact and reverse the sign. Validation, execState and the build contract
/// see nothing. This compares, for every wired input terminal, WHICH output of WHICH element
/// drives it - in the plan (the AIXML the VI was meant to be) and in the candidate (a fresh export
/// of the saved VI, or another AIXML file).
///
/// WHAT IS STABLE AND WHAT IS NOT - measured 2026-12-21 by composing four skeletons
/// (error-case, find-by-key, record-update, accumulate-across-a-loop) and reading them back with
/// our reader: uids, net names and the order of an `inputs` list change; so do a case structure's
/// output tunnel `_id`s (Out1/Out2 came back exchanged, consistently re-wired), the selector
/// spelling of an error case (`Error` -> `Error ..`) and an adapting Call's `target` (the export
/// names the `instance`). So elements are NOT paired by uid or `_id`: each gets a base identity
/// (kind plus name, target, normalised selector or constant value) and repeated ones are told
/// apart by their wired neighbourhood - the colour refinement of the proposal on issue #280, joint
/// over both documents, and refining only classes that are still ambiguous, so one miswire does
/// not spread through the whole graph. What refinement cannot pair is paired by the fewest
/// differences, and reported in those terms.
///
/// A REPAIR (#281) rewrites only input wires of an AIXML candidate, from the plan, and only when
/// every difference is such a wire; a missing or extra element is a structural change and is
/// refused. The repaired document is checked again before the answer says it matches.
/// </summary>
internal static class WiringCheck
{
    /// <summary>Attributes that hold ONE net, beside the <c>inputs</c> list.</summary>
    private static readonly string[] SingleNetAttributes = ["selectin", "cond", "count", "maxin", "timeoutin", "workersin"];

    /// <summary>Elements that carry no wire and decide nothing about one.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal) { "FreeLabel" };

    private static readonly Regex Escape = new(@"\\([0-9A-Fa-f]{2})", RegexOptions.CultureInvariant);

    internal sealed class Element
    {
        public required string Uid { get; init; }
        public required string Kind { get; init; }
        public required string Identity { get; init; }
        public required string Label { get; init; }
        public Element? Parent { get; set; }
        public XElement Xml { get; init; } = null!;
        /// <summary>input terminal -> raw net reference, as written (unescaped terminal).</summary>
        public Dictionary<string, string> Inputs { get; } = new(StringComparer.Ordinal);
        /// <summary>output terminal -> net name as declared.</summary>
        public Dictionary<string, string> Outputs { get; } = new(StringComparer.Ordinal);
    }

    internal sealed record Endpoint(Element Element, string Terminal);

    internal sealed class Graph
    {
        public string Name { get; init; } = "";
        public List<Element> Elements { get; } = [];
        public Dictionary<string, Element> ByUid { get; } = new(StringComparer.Ordinal);
        /// <summary>consumer (element, input terminal) -> driver (element, output terminal).</summary>
        public Dictionary<(Element, string), Endpoint> Drivers { get; } = [];
        /// <summary>A structure's tunnel and the frame tunnel with the same _id: one wire through the border.</summary>
        public List<(Element Outer, Element Inner)> Passes { get; } = [];
        /// <summary>References that name no net and no element output - inline expressions.</summary>
        public List<string> Unresolved { get; } = [];
    }

    internal sealed record Difference(string Code, string Message, string? PlanUid = null, string? CandidateUid = null,
                                      string? Terminal = null);

    internal sealed record Outcome(bool Matched, int WiredInputs, List<Difference> Differences, List<string> NotChecked,
                                   Dictionary<Element, Element> Pairs, Graph Plan, Graph Candidate);

    // ---------------------------------------------------------------- reading

    internal static Graph Read(string xml, string what)
    {
        var expanded = AixmlShorthand.Expand(xml).Xml;
        XDocument document;
        try { document = XDocument.Parse(expanded); }
        catch (XmlException e) { throw new FormatException($"{what} is not readable XML: {e.Message}"); }
        if (document.Root is not { Name.LocalName: "VI" } root)
            throw new FormatException($"{what} has no <VI> root.");

        var graph = new Graph { Name = (string?)root.Attribute("_name") ?? "" };
        void Walk(XElement node, Element? parent)
        {
            foreach (var child in node.Elements())
            {
                var kind = child.Name.LocalName;
                var uid = (string?)child.Attribute("uid");
                if (Skipped.Contains(kind) || string.IsNullOrWhiteSpace(uid)) { Walk(child, parent); continue; }
                if (graph.ByUid.ContainsKey(uid))
                    throw new FormatException($"{what}: uid \"{uid}\" occurs twice, so a net cannot be followed.");
                var element = new Element
                {
                    Uid = uid, Kind = kind, Identity = IdentityOf(child), Label = LabelOf(child), Parent = parent, Xml = child,
                };
                foreach (var (term, net) in Pairs((string?)child.Attribute("inputs"), what, uid)) element.Inputs[term] = net;
                foreach (var attribute in SingleNetAttributes)
                    if ((string?)child.Attribute(attribute) is { Length: > 0 } single) element.Inputs["@" + attribute] = single;
                foreach (var (term, net) in Pairs((string?)child.Attribute("outputs"), what, uid)) element.Outputs[term] = net;
                graph.Elements.Add(element);
                graph.ByUid[uid] = element;
                Walk(child, element);
            }
        }
        Walk(root, null);

        var producers = new Dictionary<string, Endpoint>(StringComparer.Ordinal);
        foreach (var e in graph.Elements)
            foreach (var (term, net) in e.Outputs)
                if (net.Length > 0 && !producers.TryAdd(net, new Endpoint(e, term)))
                    throw new FormatException($"{what}: net \"{net}\" has two producers (uid {producers[net].Element.Uid} and {e.Uid}).");

        foreach (var e in graph.Elements)
            foreach (var (term, net) in e.Inputs)
            {
                if (net.Length == 0) continue;
                if (Resolve(net, producers, graph) is { } driver) graph.Drivers[(e, term)] = driver;
                else if (term.StartsWith('@') && net is "true" or "false") { }   // cond="true": a flag, no wire
                else graph.Unresolved.Add($"{Describe(e)} terminal \"{Shown(term)}\": \"{net}\"");
            }

        // a frame's tunnel continues the structure's tunnel with the same _id
        foreach (var structure in graph.Elements)
        {
            var outer = graph.Elements.Where(t => t.Parent == structure && t.Kind == "Tunnel").ToList();
            if (outer.Count == 0) continue;
            foreach (var frame in graph.Elements.Where(f => f.Parent == structure && f.Kind != "Tunnel"))
                foreach (var inner in graph.Elements.Where(t => t.Parent == frame && t.Kind == "Tunnel"))
                    if (outer.FirstOrDefault(o => (string?)o.Xml.Attribute("_id") == (string?)inner.Xml.Attribute("_id")) is { } o)
                        graph.Passes.Add((o, inner));
        }
        return graph;
    }

    private static Endpoint? Resolve(string net, Dictionary<string, Endpoint> producers, Graph graph)
    {
        if (producers.TryGetValue(net, out var declared)) return declared;
        var dot = net.IndexOf('.');
        if (dot > 0 && graph.ByUid.TryGetValue(net[..dot], out var element))
        {
            var term = Unescape(net[(dot + 1)..]);
            if (term.Length > 0 && !term.StartsWith('.')) return new Endpoint(element, term);
        }
        return null;
    }

    private static IEnumerable<(string Term, string Net)> Pairs(string? list, string what, string uid)
    {
        if (string.IsNullOrEmpty(list)) yield break;
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in list.Split(','))
        {
            if (entry.Length == 0) continue;
            var colon = entry.IndexOf(':');
            if (colon < 0) throw new FormatException($"{what}: uid {uid} has the entry \"{entry}\" with no terminal:net colon.");
            var term = Unescape(entry[..colon]);
            // a REPEATING terminal (Build Array's `element`, Concatenate Strings' `string`) is one
            // slot per entry, in order: the second is `element#2`, so none overwrites another
            var n = seen.TryGetValue(term, out var count) ? count + 1 : 1;
            seen[term] = n;
            yield return (n == 1 ? term : $"{term}#{n}", entry[(colon + 1)..]);
        }
    }

    /// <summary>`element#2` -> (`element`, 2); a plain name -> (name, 1).</summary>
    private static (string Name, int Occurrence) Slot(string term)
    {
        var hash = term.LastIndexOf('#');
        return hash > 0 && int.TryParse(term[(hash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 1
            ? (term[..hash], n) : (term, 1);
    }

    internal static string Unescape(string text) =>
        Escape.Replace(text, m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    private static string IdentityOf(XElement e)
    {
        var kind = e.Name.LocalName;
        string A(string name) => Unescape((string?)e.Attribute(name) ?? "");
        return kind switch
        {
            "Control" or "Indicator" or "Node" or "Structure" => $"{kind}|{A("_name")}",
            "Call" => $"Call|{CallName(e).ToLowerInvariant()}",
            "Constant" => $"Constant|{ConstantValue(A("value"))}",
            "CaseFrame" => $"CaseFrame|{Selector(A("selector"))}",
            // a tunnel's _id is NOT stable (case output tunnels came back renumbered); its side is
            "Tunnel" => $"Tunnel|{(A("_id").StartsWith("Out", StringComparison.Ordinal) ? "out" : "in")}|{A("mode")}",
            _ => kind,
        };
    }

    /// <summary>An adapting Call is exported by its instance, so the instance is its name.</summary>
    private static string CallName(XElement e) =>
        Unescape((string?)e.Attribute("instance") is { Length: > 0 } instance ? instance : (string?)e.Attribute("target") ?? "");

    private static string Selector(string selector)
    {
        var s = selector.Trim();
        if (s.EndsWith("..", StringComparison.Ordinal) && !s[..^2].Contains("..", StringComparison.Ordinal)) s = s[..^2].TrimEnd();
        return s.Trim('"');
    }

    private static string ConstantValue(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d.ToString("R", CultureInfo.InvariantCulture)
            : value.Trim();

    private static string LabelOf(XElement e)
    {
        string A(string name) => Unescape((string?)e.Attribute(name) ?? "");
        var kind = e.Name.LocalName;
        return kind switch
        {
            "Control" or "Indicator" or "Node" or "Structure" => $"{kind} '{A("_name")}'",
            "Call" => $"Call '{CallName(e)}'",
            "Constant" => A("_name") is { Length: > 0 } n ? $"Constant '{n}'" : $"Constant {A("value")}",
            "CaseFrame" => $"frame '{Selector(A("selector"))}'",
            "Tunnel" => $"tunnel {A("_id")}",
            _ => kind,
        };
    }

    internal static string Describe(Element e)
    {
        var where = e.Parent is { } p && e.Kind is "Tunnel" or "Left" or "Right" or "CaseFrame"
            ? $" of {p.Label}" + (p.Kind == "ShiftReg" && p.Parent is { } loop ? $" of {loop.Label}" : "")
            : "";
        return $"{e.Label}{where} (uid {e.Uid})";
    }

    private static string Shown(string term) => term.StartsWith('@') ? term[1..] : term;

    // ---------------------------------------------------------------- pairing

    /// <summary>Every plan element to its candidate element, where one could be told.</summary>
    internal static Dictionary<Element, Element> Pair(Graph plan, Graph candidate)
    {
        var all = plan.Elements.Select(e => (Side: 0, E: e)).Concat(candidate.Elements.Select(e => (Side: 1, E: e))).ToList();
        var palette = new Dictionary<string, int>(StringComparer.Ordinal);
        var colour = all.ToDictionary(x => x.E, x => Palette(palette, x.E.Identity));

        var neighbours = all.ToDictionary(x => x.E, _ => new List<(string Edge, Element Other)>());
        foreach (var g in new[] { plan, candidate })
        {
            foreach (var ((sink, term), driver) in g.Drivers)
            {
                neighbours[sink].Add(($"in|{term}|{driver.Terminal}", driver.Element));
                neighbours[driver.Element].Add(($"out|{driver.Terminal}|{term}", sink));
            }
            foreach (var e in g.Elements.Where(e => e.Parent is not null))
            {
                neighbours[e].Add(("parent", e.Parent!));
                neighbours[e.Parent!].Add(("child", e));
            }
            foreach (var (outer, inner) in g.Passes)
            {
                neighbours[outer].Add(("passIn", inner));
                neighbours[inner].Add(("passOut", outer));
            }
        }

        // refine only classes that are still ambiguous: a class with one member on each side is
        // settled and keeps its colour, so one miswire does not recolour everything behind it
        for (var round = 0; round < all.Count; round++)
        {
            var counts = all.GroupBy(x => colour[x.E]).ToDictionary(g => g.Key, g => (P: g.Count(x => x.Side == 0), C: g.Count(x => x.Side == 1)));
            var next = new Dictionary<Element, int>();
            var signatures = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (_, e) in all)
            {
                var (p, c) = counts[colour[e]];
                var signature = colour[e].ToString(CultureInfo.InvariantCulture);
                if (p > 1 || c > 1)
                    signature += "|" + string.Join(";", neighbours[e].Select(n => $"{n.Edge}>{colour[n.Other]}").Order(StringComparer.Ordinal));
                next[e] = Palette(signatures, signature);
            }
            var changed = next.Values.Distinct().Count() != colour.Values.Distinct().Count();
            colour = next;
            if (!changed) break;
        }

        var pairs = new Dictionary<Element, Element>();
        var taken = new HashSet<Element>();
        foreach (var group in all.GroupBy(x => colour[x.E]))
        {
            var p = group.Where(x => x.Side == 0).Select(x => x.E).ToList();
            var c = group.Where(x => x.Side == 1).Select(x => x.E).ToList();
            // equal neighbourhoods on both sides: interchangeable for the wiring, any order serves
            if (p.Count == c.Count)
                for (var i = 0; i < p.Count; i++) { pairs[p[i]] = c[i]; taken.Add(c[i]); }
        }

        // what refinement left: pair by base identity, choosing the order with the fewest differences
        var restP = plan.Elements.Where(e => !pairs.ContainsKey(e)).ToList();
        var restC = candidate.Elements.Where(e => !taken.Contains(e)).ToList();
        foreach (var identity in restP.Select(e => e.Identity).Distinct().ToList())
        {
            var p = restP.Where(e => e.Identity == identity).ToList();
            var c = restC.Where(e => e.Identity == identity).ToList();
            if (c.Count == 0) continue;
            foreach (var (a, b) in BestOrder(p, c, pairs, plan, candidate)) { pairs[a] = b; taken.Add(b); restC.Remove(b); }
        }
        return pairs;
    }

    private static int Palette(Dictionary<string, int> palette, string key) =>
        palette.TryGetValue(key, out var v) ? v : palette[key] = palette.Count;

    private static IEnumerable<(Element, Element)> BestOrder(List<Element> p, List<Element> c,
        Dictionary<Element, Element> pairs, Graph plan, Graph candidate)
    {
        int Cost(Element a, Element b) => LocalDifferences(a, b, pairs, plan, candidate);
        var n = Math.Min(p.Count, c.Count);
        if (p.Count <= 6 && c.Count <= 6)
        {
            // permute the larger side, so the elements left over are the worst fits, not the last ones
            var plansShorter = p.Count <= c.Count;
            var fixedSide = plansShorter ? p : c;
            var moving = plansShorter ? c : p;
            List<(Element, Element)>? best = null;
            var bestCost = int.MaxValue;
            foreach (var order in Permutations(moving, n))
            {
                var cost = 0;
                for (var i = 0; i < n && cost < bestCost; i++)
                    cost += plansShorter ? Cost(fixedSide[i], order[i]) : Cost(order[i], fixedSide[i]);
                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = fixedSide.Zip(order).Select(z => plansShorter ? (z.First, z.Second) : (z.Second, z.First)).ToList();
                }
            }
            return best ?? [];
        }
        var result = new List<(Element, Element)>();
        var free = new List<Element>(c);
        foreach (var a in p.Take(n))
        {
            var b = free.MinBy(x => Cost(a, x))!;
            free.Remove(b);
            result.Add((a, b));
        }
        return result;
    }

    private static IEnumerable<List<Element>> Permutations(List<Element> items, int length)
    {
        if (length == 0) { yield return []; yield break; }
        for (var i = 0; i < items.Count; i++)
        {
            var rest = items.Where((_, j) => j != i).ToList();
            foreach (var tail in Permutations(rest, length - 1)) yield return [items[i], .. tail];
        }
    }

    /// <summary>Wires and parent of <paramref name="a"/> that disagree with <paramref name="b"/>, judged by the pairs so far.</summary>
    private static int LocalDifferences(Element a, Element b, Dictionary<Element, Element> pairs, Graph plan, Graph candidate)
    {
        var cost = 0;
        if (a.Parent is { } pa && pairs.TryGetValue(pa, out var mapped) && mapped != b.Parent) cost += 2;
        foreach (var ((sink, term), driver) in plan.Drivers.Where(d => d.Key.Item1 == a))
        {
            candidate.Drivers.TryGetValue((b, term), out var found);
            if (found is null || !pairs.TryGetValue(driver.Element, out var want) || want != found.Element || found.Terminal != driver.Terminal)
                cost++;
        }
        foreach (var ((sink, term), driver) in plan.Drivers.Where(d => d.Value.Element == a))
            if (pairs.TryGetValue(sink, out var cs) && (!candidate.Drivers.TryGetValue((cs, term), out var f) || f.Element != b))
                cost++;
        return cost;
    }

    // ---------------------------------------------------------------- comparing

    internal static Outcome Compare(string planXml, string candidateXml)
    {
        var plan = Read(planXml, "the plan");
        var candidate = Read(candidateXml, "the candidate");
        var pairs = Pair(plan, candidate);
        var back = pairs.ToDictionary(kv => kv.Value, kv => kv.Key);
        var differences = new List<Difference>();

        string PlanSide(Endpoint? e) => e is null ? "unwired" : $"{Describe(e.Element)} terminal \"{Shown(e.Terminal)}\"";
        string CandidateSide(Endpoint? e) => e is null ? "unwired"
            : back.TryGetValue(e.Element, out var p)
                ? $"{Describe(p)} terminal \"{Shown(e.Terminal)}\""
                : $"{e.Element.Label} (candidate uid {e.Element.Uid}, not in the plan) terminal \"{Shown(e.Terminal)}\"";

        string CandidateParent(Element c) => c.Parent is not { } y ? "the top-level diagram"
            : back.TryGetValue(y, out var py) ? Describe(py) : $"{y.Label} (candidate uid {y.Uid}, not in the plan)";

        foreach (var e in plan.Elements.Where(e => !pairs.ContainsKey(e)))
            differences.Add(new Difference("missing", $"{Describe(e)} is in the plan but not in the candidate.", PlanUid: e.Uid));
        foreach (var e in candidate.Elements.Where(e => !back.ContainsKey(e)))
            differences.Add(new Difference("unexpected", $"{e.Label} (candidate uid {e.Uid}) is not in the plan.", CandidateUid: e.Uid));

        foreach (var (p, c) in pairs)
            if (p.Parent is { } pp && (!pairs.TryGetValue(pp, out var cp) || cp != c.Parent)
                || p.Parent is null && c.Parent is not null)
                differences.Add(new Difference("moved",
                    $"{Describe(p)} sits in {(p.Parent is { } x ? Describe(x) : "the top-level diagram")} in the plan, " +
                    $"in {CandidateParent(c)} in the candidate.",
                    p.Uid, c.Uid));

        // THE PANEL TERMINAL ITSELF (#280: "panel terminal identities"; #281 refused a changed
        // connector index): type, pane slot, connection and typedef of every paired Control and
        // Indicator. A caller binds by slot, so a moved conIdx breaks it as surely as a wrong wire.
        foreach (var (p, c) in pairs.Where(kv => kv.Key.Kind is "Control" or "Indicator"))
            foreach (var (what, planned, found) in PanelFacts(p.Xml).Zip(PanelFacts(c.Xml),
                         (a, b) => (a.What, a.Value, b.Value)))
                if (!string.Equals(planned, found, StringComparison.OrdinalIgnoreCase))
                    differences.Add(new Difference("panel",
                        $"{Describe(p)}: {what} is {Quoted(planned)} in the plan, {Quoted(found)} in the candidate.",
                        p.Uid, c.Uid));

        var wired = 0;
        foreach (var (p, c) in pairs)
        {
            var terms = p.Inputs.Keys.Concat(c.Inputs.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            foreach (var term in terms)
            {
                plan.Drivers.TryGetValue((p, term), out var want);
                candidate.Drivers.TryGetValue((c, term), out var found);
                if (want is not null) wired++;
                var same = want is null && found is null
                           || want is not null && found is not null && want.Terminal == found.Terminal
                              && pairs.TryGetValue(want.Element, out var m) && m == found.Element;
                if (!same)
                    differences.Add(new Difference("driver",
                        $"{Describe(p)} terminal \"{Shown(term)}\": the plan wires it from {PlanSide(want)}, the candidate from {CandidateSide(found)}.",
                        p.Uid, c.Uid, term));
            }
        }

        var notChecked = plan.Unresolved.Select(u => "plan: " + u).Concat(candidate.Unresolved.Select(u => "candidate: " + u)).ToList();
        return new Outcome(differences.Count == 0, wired, differences, notChecked, pairs, plan, candidate);
    }

    /// <summary>
    /// What a panel terminal IS, apart from its wires, normalised so that only a real change differs:
    /// the type without white space; the pane slot; its connection - written or, with a slot and none
    /// written, `required` (the rule of the composer and the reader) - and its typedef path.
    /// </summary>
    private static IEnumerable<(string What, string Value)> PanelFacts(XElement e)
    {
        string A(string name) => Unescape((string?)e.Attribute(name) ?? "");
        var slot = A("conIdx").Trim();
        yield return ("its type", Regex.Replace(A("type"), @"\s+", ""));
        yield return ("its connector pane slot (conIdx)", slot.Length == 0 ? "" : slot.TrimStart('0') is { Length: > 0 } n ? n : "0");
        yield return ("its connection", slot.Length == 0 ? "" : A("connection") is { Length: > 0 } rule ? rule : "required");
        yield return ("its typedef (ctl)", A("ctl").Replace('/', '\\').Trim());
    }

    private static string Quoted(string value) => value.Length == 0 ? "none" : $"\"{value}\"";

    // ---------------------------------------------------------------- repairing

    internal sealed record Repaired(string? Xml, int WiresChanged, string? Refusal);

    /// <summary>
    /// The candidate's own text with each differing INPUT wire set to what the plan says, mapped onto
    /// the candidate's uids and nets. Refused when any difference is not an input wire, or a wire's
    /// plan driver has no counterpart in the candidate.
    /// </summary>
    internal static Repaired Repair(string candidateXml, Outcome outcome)
    {
        var structural = outcome.Differences.Where(d => d.Code != "driver").ToList();
        if (structural.Count > 0)
            return new Repaired(null, 0, "Only input wires are repaired; these differences are structural: " +
                                         string.Join(" ", structural.Select(d => d.Message)));
        if (outcome.Differences.Count == 0) return new Repaired(candidateXml, 0, null);

        // THE CANDIDATE'S OWN TEXT IS EDITED, not re-serialised: an XDocument round trip joined
        // multi-line attributes, wrote " />" and moved the declaration (measured 2026-12-21 on the
        // error-case skeleton), against #281's "formatting outside the repaired input values kept".
        // Only the value of each attribute a repair touches is rewritten, entry by entry.
        XDocument document;
        try { document = XDocument.Parse(candidateXml, LoadOptions.SetLineInfo); }
        catch (XmlException e) { return new Repaired(null, 0, $"The candidate is not readable XML: {e.Message}"); }
        var byUid = document.Descendants().Where(e => e.Attribute("uid") is not null)
                            .GroupBy(e => (string)e.Attribute("uid")!).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // (element, attribute) -> the slots to set in it: (terminal name, occurrence, net)
        var wanted = new Dictionary<(XElement Element, string Attribute), List<(string Name, int Occurrence, string Net)>>();
        foreach (var difference in outcome.Differences)
        {
            var p = outcome.Plan.ByUid[difference.PlanUid!];
            var c = outcome.Pairs[p];
            var term = difference.Terminal!;
            outcome.Plan.Drivers.TryGetValue((p, term), out var want);
            string net;
            if (want is null) net = "";
            else if (!outcome.Pairs.TryGetValue(want.Element, out var driver))
                return new Repaired(null, 0, $"{difference.Message} Its plan driver has no counterpart in the candidate.");
            else
                net = driver.Outputs.TryGetValue(want.Terminal, out var declared) && declared.Length > 0
                    ? declared
                    : $"{driver.Uid}.{EscapeTerm(want.Terminal)}";

            if (!byUid.TryGetValue(c.Uid, out var target))
                return new Repaired(null, 0, $"Candidate uid {c.Uid} was not found again in its own text.");
            var key = (target, term.StartsWith('@') ? term[1..] : "inputs");
            if (!wanted.TryGetValue(key, out var slots)) wanted[key] = slots = [];
            var (name, occurrence) = term.StartsWith('@') ? (term, 1) : Slot(term);
            slots.Add((name, occurrence, net));
        }

        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < candidateXml.Length; i++)
            if (candidateXml[i] == '\n') lineStarts.Add(i + 1);
        int Offset(IXmlLineInfo info) => lineStarts[info.LineNumber - 1] + info.LinePosition - 1;

        var edits = new List<(int Start, int Length, string Text)>();
        foreach (var ((element, attributeName), slots) in wanted)
        {
            var attribute = element.Attribute(attributeName);
            if (attribute is null)
            {
                // no such attribute yet: inserted right after the element's name
                var value = attributeName == "inputs"
                    ? string.Join(",", slots.Select(x => $"{XmlText(EscapeTerm(x.Name), '"')}:{XmlText(x.Net, '"')}"))
                    : XmlText(slots[0].Net, '"');
                var at = Offset(element);
                if (candidateXml[at] == '<') at++;
                at += element.Name.LocalName.Length;
                edits.Add((at, 0, $" {attributeName}=\"{value}\""));
                continue;
            }
            var nameAt = Offset(attribute);
            var equals = candidateXml.IndexOf('=', nameAt);
            var open = equals;
            while (open < candidateXml.Length && candidateXml[open] is not ('"' or '\'')) open++;
            var quote = candidateXml[open];
            var close = candidateXml.IndexOf(quote, open + 1);
            if (equals < 0 || open >= candidateXml.Length || close < 0)
                return new Repaired(null, 0, $"The {attributeName} of candidate uid {(string?)element.Attribute("uid")} was not found again in its own text.");
            var raw = candidateXml[(open + 1)..close];

            string rewritten;
            if (attributeName != "inputs") rewritten = XmlText(slots[0].Net, quote);
            else
            {
                var entries = raw.Length == 0 ? [] : raw.Split(',').ToList();
                foreach (var (name, occurrence, net) in slots)
                {
                    var index = -1;
                    for (int i = 0, found = 0; i < entries.Count && index < 0; i++)
                        if (entries[i].IndexOf(':') is var k and > 0
                            && Unescape(System.Net.WebUtility.HtmlDecode(entries[i][..k])) == name && ++found == occurrence)
                            index = i;
                    if (index >= 0) entries[index] = entries[index][..(entries[index].IndexOf(':') + 1)] + XmlText(net, quote);
                    else entries.Add($"{XmlText(EscapeTerm(name), quote)}:{XmlText(net, quote)}");
                }
                rewritten = string.Join(",", entries);
            }
            edits.Add((open + 1, close - open - 1, rewritten));
        }

        var text = candidateXml;
        foreach (var (at, length, replacement) in edits.OrderByDescending(e => e.Start))
            text = text[..at] + replacement + text[(at + length)..];
        return new Repaired(text, outcome.Differences.Count, null);
    }

    /// <summary>A value as XML attribute text inside <paramref name="quote"/> quotes.</summary>
    private static string XmlText(string value, char quote) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
             .Replace(quote == '"' ? "\"" : "'", quote == '"' ? "&quot;" : "&apos;", StringComparison.Ordinal);

    private static string EscapeTerm(string term) =>
        term.Replace("\\", "\\5C", StringComparison.Ordinal).Replace(",", "\\2C", StringComparison.Ordinal)
            .Replace(":", "\\3A", StringComparison.Ordinal);

    internal static JsonArray ToJson(IEnumerable<Difference> differences) =>
        new(differences.Select(d => (JsonNode)new JsonObject
        {
            ["code"] = d.Code,
            ["message"] = d.Message,
            ["terminal"] = d.Terminal is null ? null : Shown(d.Terminal),
            ["planUid"] = d.PlanUid,
            ["candidateUid"] = d.CandidateUid,
        }).ToArray());
}
