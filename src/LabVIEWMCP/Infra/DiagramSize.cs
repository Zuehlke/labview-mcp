using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// How big a generated block diagram is, measured after generation and estimated before it.
///
/// WHY. The user's standing rule is a diagram of about 1920 x 1080, and for weeks nothing measured
/// it, so nothing held it: rendered 2026-09-25, the ATM main VI of three consecutive agent builds
/// came out 3306, 3456 and 4152 px wide and its state machine 2116, 2963 and 2012 - every one over,
/// with every other check in the chain green. A rule without a measurement is advice.
///
/// TWO HALVES, because they answer different questions at different times:
///
///   - <see cref="Chain"/> reads the AIXML and finds the LONGEST DEPENDENCY CHAIN, in stages - a
///     Node or a Call is one stage, a structure is one plus the longest chain inside it. It costs no
///     LabVIEW, so it can run BEFORE a diagram is generated, and it names the elements along the
///     chain, which is what says WHICH stretch to fold into a subVI. Calibrated 2026-09-25 against
///     renders of fifteen generated VIs: on the big diagrams one stage is about 145-185 px (25
///     stages 4152 px, 24 stages 3456, 22 stages 3306, 16 stages 2963, 12 stages 2012 and 2116), so
///     1920 px is about 11-12 stages. The budget is 10, leaving room for long constants and labels,
///     which widen a diagram without adding a stage (a 3-stage message builder rendered 1090 px).
///   - <see cref="PngSize"/> reads the rendered top-level diagram, which is the verdict. LabVIEW's
///     auto-layout decides the geometry and AIXML carries none, so only a render knows.
///
/// WHAT THE CHAIN MEANS FOR THE FIX, and it corrects docs/cold-build-atm-cld.md §11, which read
/// "width only comes down by merging sequential subVIs": width follows the chain, so the fix is to
/// fold a SEQUENTIAL stretch of it into ONE new subVI - one call in place of k stages. Factoring
/// parallel work buys height and leaves width alone.
/// </summary>
internal static class DiagramSize
{
    internal const int MaxWidth = 1920;
    internal const int MaxHeight = 1080;
    internal const int MaxChainStages = 10;

    /// <summary>What a UNIT TEST VI may be over the budget and still be done: "about 1920 x 1080" is the
    /// rule, and in ATM run cold-7 all three test agents made a second and third pass over diagrams of
    /// 1962 to 2075 px - about 50 s for a VI whose reader looks at one case at a time (2026-12-30).</summary>
    internal const double TestViTolerance = 0.10;

    /// <summary>What ANY VI may be over: "about 1920 x 1080" is the rule, and a repeated generation for two pixels is
    /// none it asks for. In ATM run cold-17 `Read Accounts.vi` came out 1922, 1922 and 1921 px wide and was generated
    /// until it was 1834, about two minutes. 3 % is 57 px of width and 32 of height - less than one node, so nothing
    /// a fold would be made for fits under it (2026-12-31).</summary>
    internal const double Tolerance = 0.03;

    /// <summary>A test VI: its diagram calls Caraya.</summary>
    internal static bool IsTestVi(string? xml) => xml?.Contains("target=\"Caraya.lvlib", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>A PNG's pixel size off its IHDR chunk, or null when the file is not a PNG.</summary>
    internal static (int Width, int Height)? PngSize(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[24];
            if (stream.Read(head, 0, 24) < 24) return null;
            if (head[0] != 0x89 || head[1] != (byte)'P' || head[2] != (byte)'N' || head[3] != (byte)'G') return null;
            static int BigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
            return (BigEndian(head, 16), BigEndian(head, 20));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The longest chain of a whole document, or null when it does not parse.</summary>
    internal sealed record ChainResult(double Stages, JsonArray Chain);

    /// <summary>
    /// The width the diagram will come out at, FROM THE TEXT ALONE, and the elements that take most of it
    /// (`px` each, a structure's with what it holds). Fitted 2026-12-30 to 30 generated VIs of ATM run cold-9, 274 to
    /// 2005 px: off by 13 % (rms), 31 % at worst, where stages alone span 94 to 274 px each. It reads what widens a
    /// diagram without adding a stage - an array constant, a formula's longest line, a long text
    /// (docs/diagram-size.md §7). An estimate: the render is the verdict.
    /// </summary>
    internal sealed record WidthResult(int Pixels, JsonArray Widest);

    internal static WidthResult? EstimateWidth(string xml)
    {
        XElement root;
        try { root = XElement.Parse(xml); }
        catch (XmlException) { return null; }
        var path = new Analysis(root, inPixels: true).Of(root);
        var all = new List<(string Element, double Px)>();
        void Collect(JsonArray chain)
        {
            foreach (var e in chain.OfType<JsonObject>())
            {
                all.Add((e["element"]!.GetValue<string>(), e["px"]!.GetValue<double>()));
                if (e["inside"] is JsonArray inside) Collect(inside);
            }
        }
        Collect(path.Chain);
        return new WidthResult((int)Math.Round(path.Stages),
            new JsonArray([.. all.Where(e => e.Px >= 250).OrderByDescending(e => e.Px).Take(5)
                .Select(e => (JsonNode)new JsonObject { ["element"] = e.Element, ["px"] = (int)e.Px })]));
    }

    /// <summary>`Formula Node 640 px, constant "Cases" 465 px` - what a reader can act on, or "".</summary>
    internal static string WidestText(WidthResult? width) => width is not { Widest.Count: > 0 } w ? ""
        : " The widest elements on that chain (estimated): " +
          string.Join(", ", w.Widest.Select(e => $"{e!["element"]} {e["px"]} px")) + ".";

    internal static ChainResult? Chain(string xml)
    {
        XElement root;
        try { root = XElement.Parse(xml); }
        catch (XmlException) { return null; }
        return new Analysis(root).Of(root);
    }

    /// <summary>
    /// The step a generator adds to its answer: the measured size, the chain, and the verdict.
    /// <paramref name="size"/> null means no render was obtained - reported, never guessed.
    /// </summary>
    internal static JsonObject Step((int Width, int Height)? size, ChainResult? chain, bool testVi = false, WidthResult? estimate = null)
    {
        var allowed = testVi ? TestViTolerance : Tolerance;
        var within = size is { } s ? Fits(s, allowed) : (bool?)null;
        var step = new JsonObject
        {
            ["step"] = "diagramSize",
            ["measured"] = size is not null,
            ["width"] = size?.Width,
            ["height"] = size?.Height,
            ["budget"] = $"{MaxWidth} x {MaxHeight}",
            ["withinBudget"] = within,
            ["longestChainStages"] = chain?.Stages,
            ["chainBudgetStages"] = MaxChainStages,
            ["longestChain"] = chain?.Chain.DeepClone(),
        };
        step["note"] = within == true && size is { } z && (z.Width > MaxWidth || z.Height > MaxHeight)
            ? $" {z.Width} x {z.Height} px is a little over {MaxWidth} x {MaxHeight}, which {(testVi ? "a test VI" : "a VI")} may be " +
              string.Create(System.Globalization.CultureInfo.InvariantCulture, $"(up to {allowed * 100:0} %): done, no second pass for the size.")
            : Note(size, chain, testVi) + (size is { } over && over.Width > MaxWidth ? WidestText(estimate) : "");
        return step;
    }

    /// <summary>Within the budget, or over it by no more than <paramref name="allowed"/>.</summary>
    internal static bool Fits((int Width, int Height) size, double allowed) =>
        size.Width <= MaxWidth * (1 + allowed) && size.Height <= MaxHeight * (1 + allowed);

    /// <summary>What the answer says about size - empty when the diagram is within budget.</summary>
    internal static string Note((int Width, int Height)? size, ChainResult? chain, bool testVi = false)
    {
        if (size is not { } s)
            return " The block diagram could not be rendered, so its size is NOT known - call " +
                   "lvai_render_diagrams and read the top-level PNG before calling it done.";
        // THE STAGES OVER THEIR GUIDE WHILE THE PIXELS FIT: said, not silent. The answer carried
        // `longestChainStages: 12` beside `chainBudgetStages: 10` and `withinBudget: true` with no
        // word, and an agent of the pump-station cold build (2026-11-01) had to guess which one
        // counts. The rendered size is the verdict; the stage count is the predictor before it.
        if (s.Width <= MaxWidth && s.Height <= MaxHeight)
            return chain is { } c && c.Stages > MaxChainStages
                ? $" The longest chain is {c.Stages} stages against the guide of {MaxChainStages}, but " +
                  $"the rendered diagram ({s.Width} x {s.Height} px) fits the budget, and the rendered " +
                  "size is the verdict - nothing to fold."
                : "";
        var wide = s.Width > MaxWidth;
        return $" THE BLOCK DIAGRAM IS OVER THE SIZE BUDGET: {s.Width} x {s.Height} px against " +
               $"{MaxWidth} x {MaxHeight}." +
               // the advice for code was followed literally: six generations of one test VI, 2514 to 2277 px,
               // until its agent moved cases to another test VI (ATM run cold-10)
               (testVi
                   ? " This is a TEST VI: move whole CASES to another test VI, about three per VI, in ONE step. " +
                     "Shorter texts and a folded helper win a few pixels and cost a generation each."
                : wide
                   ? $" Width follows the longest dependency chain ({chain?.Stages ?? 0} stages here, " +
                     $"budget {MaxChainStages}) - fold a SEQUENTIAL stretch of `longestChain` into ONE " +
                     "new subVI, which puts one call where several stages were."
                   : "") +
               (s.Height > MaxHeight && !testVi
                   ? " Height follows what sits in PARALLEL - move a group of parallel nodes into a subVI."
                   : "") +
               " The VI is written and valid; the size is what needs another pass.";
    }

    private sealed class Analysis
    {
        private readonly Dictionary<string, List<XElement>> _producers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<XElement>> _consumers = new(StringComparer.Ordinal);
        private readonly Dictionary<XElement, ChainResult> _memo = [];

        private readonly bool _inPixels;

        internal Analysis(XElement root, bool inPixels = false)
        {
            _inPixels = inPixels;
            foreach (var element in root.DescendantsAndSelf())
            {
                foreach (var net in Nets((string?)element.Attribute("outputs")))
                    Add(_producers, net, element);
                foreach (var net in Nets((string?)element.Attribute("inputs")))
                    Add(_consumers, net, element);
                // a Case selector, an Event Structure's timeout and a loop's count read a net too, without an `inputs` list
                foreach (var key in new[] { "selectin", "timeoutin", "count", "maxin", "workersin" })
                    if ((string?)element.Attribute(key) is { Length: > 0 } net && net.Contains('.'))
                        Add(_consumers, net, element);
            }
        }

        private static void Add(Dictionary<string, List<XElement>> map, string net, XElement element)
        {
            if (!map.TryGetValue(net, out var list)) map[net] = list = [];
            list.Add(element);
        }

        private static IEnumerable<string> Nets(string? list) =>
            (list ?? "").Split(',')
                .Select(entry => entry.Split(':', 2))
                .Where(parts => parts.Length == 2 && parts[1].Length > 0)
                .Select(parts => parts[1]);

        /// <summary>The element of <paramref name="container"/>'s own diagram that holds <paramref name="element"/>.</summary>
        private static XElement? Representative(XElement element, XElement container)
        {
            var x = element;
            while (x is not null && x.Parent != container) x = x.Parent;
            if (x is null) return null;
            // A shift register's Left and Right are the two ends of a feedback path: kept apart,
            // or the loop's own register would read as a cycle.
            return x.Name.LocalName == "ShiftReg" && element.Parent == x ? element : x;
        }

        internal ChainResult Of(XElement container)
        {
            if (_memo.TryGetValue(container, out var known)) return known;

            // a Case or Event structure is as wide as its widest frame
            var frames = container.Elements("CaseFrame").ToList();
            if (container.Name.LocalName == "Structure" && frames.Count > 0)
            {
                var widest = frames.Select(Of).OrderByDescending(r => r.Stages).First();
                return _memo[container] = widest;
            }

            var members = new HashSet<XElement>();
            foreach (var element in container.Descendants())
                if (Representative(element, container) is { } member) members.Add(member);

            var edges = new Dictionary<XElement, HashSet<XElement>>();
            foreach (var (net, producers) in _producers)
            {
                if (!_consumers.TryGetValue(net, out var consumers)) continue;
                foreach (var producer in producers)
                {
                    if (Representative(producer, container) is not { } from) continue;
                    foreach (var consumer in consumers)
                        if (Representative(consumer, container) is { } to && to != from)
                        {
                            if (!edges.TryGetValue(from, out var set)) edges[from] = set = [];
                            set.Add(to);
                        }
                }
            }

            var best = new Dictionary<XElement, (double Length, XElement? Next)>();
            var onStack = new HashSet<XElement>();

            double Weight(XElement x) => _inPixels ? Pixels(x) : x.Name.LocalName switch
            {
                "Structure" => 1 + Of(x).Stages,
                "Node" or "Call" => 1,
                _ => 0,
            };

            double Longest(XElement x)
            {
                if (best.TryGetValue(x, out var done)) return done.Length;
                if (!onStack.Add(x)) return 0;   // a cycle the analysis cannot order: counted once
                XElement? next = null;
                var tail = 0.0;
                foreach (var y in edges.GetValueOrDefault(x) ?? [])
                {
                    var length = Longest(y);
                    if (length > tail) { tail = length; next = y; }
                }
                onStack.Remove(x);
                var total = Weight(x) + tail;
                best[x] = (total, next);
                return total;
            }

            XElement? start = null;
            var stages = 0.0;
            foreach (var member in members)
            {
                var length = Longest(member);
                if (length > stages) { stages = length; start = member; }
            }

            var chain = new JsonArray();
            for (var x = start; x is not null; x = best[x].Next)
            {
                var weight = Weight(x);
                if (weight <= 0) continue;
                var entry = new JsonObject { ["element"] = Label(x), [_inPixels ? "px" : "stages"] = weight };
                if (x.Name.LocalName == "Structure") entry["inside"] = Of(x).Chain.DeepClone();
                chain.Add(entry);
            }

            return _memo[container] = new ChainResult(stages, chain);
        }

        /// <summary>What an element adds to the width with the wiring space behind it (<see cref="EstimateWidth"/>'s fit).</summary>
        private double Pixels(XElement x)
        {
            const double letter = 6;
            static string Plain(string? s) => (s ?? "").Replace(@"\0A", "\n").Replace(@"\3A", ":").Replace(@"\5C", @"\").Replace(@"\2C", ",");
            static int Longest(string? s) => Plain(s).Split('\n').Max(l => l.Length);
            switch (x.Name.LocalName)
            {
                case "Structure": return Of(x).Stages + 140;
                case "Call": return 75;
                case "Node" when ((string?)x.Attribute("_name"))?.Contains("Formula", StringComparison.Ordinal) == true:
                    // the composer breaks a longer line (aixml2vi.py wrap_formula, 2027-01-01)
                    return 75 + Math.Min(250, letter * Longest((string?)x.Attribute("text")));
                case "Node" when (string?)x.Attribute("fields") is { Length: > 0 } fields:
                    return 35 + letter * Plain(fields).Split(',').Max(f => f.Length - f.LastIndexOf('.') - 1);
                case "Node": return 65;
                case "Constant":
                    var type = (string?)x.Attribute("type") ?? "";
                    return type.StartsWith("array", StringComparison.Ordinal) ? 465
                        : type.StartsWith("cluster", StringComparison.Ordinal) ? 45
                        : 155 + Math.Min(400, letter * Longest((string?)x.Attribute("value")));
                case "Control" or "Indicator": return 100;
                default: return 0;
            }
        }

        private static string Label(XElement x)
        {
            var name = (string?)x.Attribute("_name") ?? x.Name.LocalName;
            var target = (string?)x.Attribute("target");
            var fields = (string?)x.Attribute("fields");
            // a POLYMORPHIC call names its instance too - the composer's report names only the
            // instance, and one answer showed the runner's Caraya call under two names
            // (`Run Tests.vi` here, `Run Test (Array Path).vi` there), 2026-11-01
            var instance = (string?)x.Attribute("instance");
            var text = x.Name.LocalName == "Call" && target is { Length: > 0 }
                ? (instance is { Length: > 0 } && instance != target ? $"{target} [{instance}]" : target)
                : target is { Length: > 0 } ? $"{name} {target}"
                : fields is { Length: > 0 } ? $"{name} {fields}"
                : name;
            return text.Replace(@"\3A", ":").Replace(@"\5C", @"\").Replace(@"\2C", ",");
        }
    }
}
