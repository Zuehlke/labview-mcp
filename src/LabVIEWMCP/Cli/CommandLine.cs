namespace LabVIEWMcp.Cli;

/// <summary>
/// Argument parsing for the CLI side-modes. Deliberately tiny and dependency-free, but
/// extracted from Program so the flag/value edge cases (missing value, a flag following a
/// flag, a non-numeric port) are actually covered by tests instead of assumed.
/// </summary>
internal static class CommandLine
{
    /// <summary>
    /// Every flag the CLI understands, and whether it consumes the token after it. This
    /// table is the only thing that makes a mistyped flag detectable, so a new flag in
    /// Program must be added here too - otherwise it is rejected as unknown.
    /// </summary>
    private static readonly Dictionary<string, bool> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["--help"] = false,
        ["-h"] = false,
        ["-?"] = false,
        ["--version"] = false,
        ["--selftest"] = false,
        ["--ensure-labview"] = false,
        ["--dump-schema"] = true, // the file is optional; the value test below handles that
        ["--watch"] = true,
        ["--diagram"] = true,
        ["--corpus"] = true, // the root is optional; the value test below handles that
        ["--examples"] = true,
        ["--palette"] = true,
        ["--panes"] = true,
        ["--pane"] = true,
        ["--include-specialised"] = false,
        ["--refresh"] = false,
        ["--port"] = true,
        ["--lvversion"] = true,
        ["--vi"] = true,
        ["--project"] = true,
        ["--timeout"] = true,
        ["--limit"] = true,
        ["--skip"] = true,
        ["--restart-every"] = true,
        ["--out"] = true,
        ["--pylv-status"] = false,
        ["--pylv-extract"] = true,
        ["--no-annotate"] = false,
        ["--create-class"] = true,
        ["--describe-class"] = true,
        ["--create-accessors"] = true,
        ["--keep-autosave"] = false,
        ["--tidy"] = false,
        ["--validate"] = true,
        ["--finish-project"] = true,
        ["--static"] = false,
        ["--access"] = true,
        ["--fields"] = true,
        ["--parent"] = true,
        ["--aixml-backend"] = true,
        ["--call"] = true,
        ["--args"] = true,
        ["--tools"] = true, // the query is optional; the value test below handles that
        ["--describe-tool"] = true,
        ["--brief"] = false,
    };

    /// <summary>
    /// The one description of the modes and flags, printed by --help and by the unknown-flag
    /// guard. Program used to carry the same list as a comment; a single source keeps the
    /// help text from drifting away from what the code actually accepts.
    /// </summary>
    public const string Usage =
        """
        LabVIEW MCP - exposes LabVIEW's private lvai.LVAI gRPC interface as MCP tools.

          LabVIEWMCP                        run as an MCP server over stdio (default)
          LabVIEWMCP --call <tool>          run one tool once, with no MCP server, and print its
                                            answer; --args <file.json> (or inline JSON, or - for
                                            stdin) holds its arguments as one JSON object. Waits
                                            for the work to end. Exit code 0 answered (the answer
                                            says whether it worked), 1 the tool threw, 2 not
                                            called. docs/cli-mode.md
          LabVIEWMCP --tools [query]        list the tools --call can run
          LabVIEWMCP --describe-tool <tool> one tool's description and arguments, as JSON
          LabVIEWMCP --brief                the orchestrator brief a server hands its client
          LabVIEWMCP --selftest             probe every read-only RPC and print a verdict table
          LabVIEWMCP --dump-schema [file]   print/write the schema the running LabVIEW serves
          LabVIEWMCP --watch <monitor>      wait for inbound LabVIEW events, minutes at a time
          LabVIEWMCP --diagram <vi>         save a VI's rendered block diagram as a PNG
          LabVIEWMCP --examples [query]     search the shipping examples (no LabVIEW needed)
          LabVIEWMCP --palette [query]      search the palette-reachable VIs (no LabVIEW needed)
          LabVIEWMCP --corpus [dir]         round-trip every VI in a tree through AIXML
          LabVIEWMCP --pane [vi]            measure one VI's connector pane and check it against
                                            NI's style guide; with no VI, print the pattern a new
                                            VI gets here (LabVIEW.ini DefaultConPane) and the table
          LabVIEWMCP --panes <files>        build the connector pane pattern table from one or
                                            more scripts/lvpane_sweep.xml outputs (no LabVIEW)
          LabVIEWMCP --ensure-labview       start LabVIEW and wait for its gRPC service
          LabVIEWMCP --pylv-status          is the bundled pylabview usable (no LabVIEW, no Python)
          LabVIEWMCP --pylv-extract <vi>    read a VI to annotated XML with pylabview, --out <dir>
          LabVIEWMCP --create-class <Name>  create a .lvclass with private data into --out <dir>;
                                            --fields "string.A,int32.B", --parent <parent.lvclass>,
                                            --project <p.lvproj>. Load-checked before it reports ok
          LabVIEWMCP --describe-class <p>   a .lvclass's ancestry, members and scope (no LabVIEW)
          LabVIEWMCP --validate <file.xml>  ask LabVIEW whether one AIXML file is acceptable;
                                            creates nothing. Chainable after --ensure-labview in
                                            ONE process, which is the only way to hit a service
                                            window shorter than a client round trip
          LabVIEWMCP --create-accessors <p>  Read/Write accessors for every private data
                                            field of a .lvclass, through LabVIEW's own
                                            wizard body. --static for static dispatch,
                                            --access Read|Write|R/W. NEEDS the owning
                                            project ACTIVE in the IDE
                                            (--no-tidy keeps the helper in the project)
          LabVIEWMCP --finish-project <p>    end of job: strip the generated helpers out of a
                                            .lvproj, restart LabVIEW so they leave memory too,
                                            and reopen the project. Does NOT save the project

          --port <n>        pin LabVIEW's gRPC port instead of discovering it
          --aixml-backend <b>  which route the tools that reach LabVIEW take when a call names none:
                            grpc (NI's service in LabVIEW), pylabview (our own composer, no
                            NI service needed; the default) or auto. Overrides
                            LABVIEWMCP_AIXML_BACKEND. docs/aixml-backends.md
          --lvversion <v>   LVVersion stamped into NEW .lvproj/.lvclass/.lvlib files,
                            as a year (2025) or a stamp (25008000). Detected from the
                            running LabVIEW otherwise; may not be NEWER than it
          --vi <path>       VI used by --selftest (defaults to a shipped LabVIEW example)
          --project <path>  .lvproj used by --selftest
          --timeout <s>     how long --watch and --ensure-labview wait (default 300),
                            and the per-VI budget for --corpus (default 90)
          --limit <n>       stop --corpus after n VIs; rows returned by --examples/--palette
          --include-specialised  let --examples list FPGA, Real-Time and toolkit examples too
          --keep-autosave   do NOT clear Documents\LabVIEW Data\LVAutoSave before starting
                            LabVIEW. It is cleared by default because leftover recovery data
                            makes LabVIEW raise a modal recovery dialog on start, and a modal
                            dialog stops the gRPC service until a human dismisses it
          --refresh         rebuild the example or palette index cache (--examples: about a
                            minute; --palette: see its own output for the measured cost)
          --skip <a,b>      substrings of a path --corpus must not touch; they are still
                            listed in the results, so the gap stays visible
          --restart-every <n>  --corpus restarts LabVIEW once n projects are open (default 40,
                            0 disables). Nothing in the lvai interface closes a project, so
                            this is the only way to give back what the sweep opens.
                            DESTRUCTIVE: it kills every LabVIEW on the machine.
          --out <path>      output file for --diagram and --panes, output directory for --corpus
          --no-annotate     --pylv-extract leaves primResID/parmIndex numbers unnamed
          --fields <spec>   --create-class private data, as <type>.<name> comma separated
          --parent <path>   --create-class parent .lvclass to derive from
          --version         print this build's version, commit and exe path, and the release
                            archive's VERSION.txt when there is one beside it. Needs no
                            LabVIEW. This is how you tell a plugin install from a hand-
                            extracted zip - or an older copy of either from a current one
          --help            print this text

        LABVIEW_GRPC_PORT works instead of --port, LABVIEWMCP_LVVERSION instead of
        --lvversion, LABVIEWMCP_AIXML_BACKEND instead of --aixml-backend. The self-test needs the LabVIEW this server connects to running,
        with its lvai gRPC service up: it comes up with LabVIEW itself, about 45 s after a cold
        start (no Nigel chat needed); open Nigel only if it is still missing after two minutes.
        """;

    public static bool HasFlag(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The token after <paramref name="name"/>, or null when absent or when the next token is
    /// itself a flag. "--vi --selftest" must not treat "--selftest" as the VI path.
    /// </summary>
    public static string? StringArg(string[] args, string name)
    {
        var index = Array.FindIndex(args,
            a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

        if (index < 0 || index + 1 >= args.Length) return null;

        var candidate = args[index + 1];
        return candidate.StartsWith("--", StringComparison.Ordinal) ? null : candidate;
    }

    public static int? IntArg(string[] args, string name) =>
        int.TryParse(StringArg(args, name), out var value) ? value : null;

    /// <summary>
    /// Tokens that look like a flag but are not one.
    ///
    /// MEASURED, from issue #7: an unrecognised flag used to be ignored, and the run fell
    /// through to the default mode - the MCP server over stdio, which then blocks reading
    /// stdin forever. One missing hyphen ("-selftest") is therefore indistinguishable from
    /// a hang, on the very first command in the README. Reported now, not ignored.
    /// </summary>
    public static IReadOnlyList<string> UnknownFlags(string[] args)
    {
        var unknown = new List<string>();

        for (var index = 0; index < args.Length; index++)
        {
            var token = args[index];
            if (!token.StartsWith('-')) continue; // a value or a positional, not our business

            if (!Known.TryGetValue(token, out var takesValue))
            {
                unknown.Add(token);
                continue;
            }

            // Step over the value so "--port -1" does not report "-1" as a flag. The "--"
            // test mirrors StringArg exactly: in "--vi --selftest" the VI has no value and
            // "--selftest" stays a flag, so both halves agree on what a value is.
            if (takesValue && index + 1 < args.Length &&
                !args[index + 1].StartsWith("--", StringComparison.Ordinal))
                index++;
        }

        return unknown;
    }

    /// <summary>
    /// The known flag a mistyped token most likely meant, or null. Compares letters and
    /// digits only, so "-selftest", "--self-test" and "--Self_Test" all reach "--selftest" -
    /// the hyphen mistakes are the ones actually observed in the wild.
    /// </summary>
    public static string? Suggest(string token)
    {
        var wanted = LettersAndDigits(token);
        return wanted.Length == 0
            ? null
            : Known.Keys.FirstOrDefault(known => LettersAndDigits(known) == wanted);
    }

    private static string LettersAndDigits(string token) =>
        new(token.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
