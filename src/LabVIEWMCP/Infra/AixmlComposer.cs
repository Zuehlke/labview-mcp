namespace LabVIEWMcp.Infra;

/// <summary>
/// The pylabview backend: AIXML -> VI through <c>aixml2vi.py</c> and VI -> AIXML through
/// <c>vi2aixml.py</c>, both run by the bundled interpreter, with no LabVIEW and no NI service.
///
/// What it is measured to do lives with the code it describes, in
/// experiments/aixml-without-grpc/FINDINGS.md: on 2026-10-10, 88 composition tests loaded and ran
/// clean, 252 of NI's 792 exports composed and 216 of those were executable, with no LabVIEW crash;
/// the reader matched NI's own export in every fact for 133 of 760 VIs. So it is a SECOND converter
/// with a known, smaller reach - never a stand-in that answers for the first.
///
/// THE COMPOSER REFUSES BY NAME what it cannot build (exit 2, `UNSUPPORTED: ...`), and that is what
/// makes it safe to put behind a switch: it does not write a VI that is silently different.
///
/// Three things are located, and each answers "not available" with the places searched rather than
/// throwing - the same contract as <see cref="PyLabview.Locate"/>:
///   the interpreter   the pylabview bundle (PyLabview.Locate)
///   the composer      LABVIEWMCP_AIXML_COMPOSER, else scripts\aixml-pylabview of a source checkout
///                     (read live, so a Python edit needs no rebuild), else the one beside the exe
///   the parts         LABVIEWMCP_AIXML_PARTS, else &lt;composer&gt;\parts, else the cache's aixml-parts
/// Code AND parts ship since 2026-10-12, as scripts\aixml-pylabview under scripts\ like every
/// other helper - the user's decision that the release carries everything the backend needs,
/// the helper parts NI's converter built from our own AIXML included. Nothing of it is in
/// experiments\ any more; that folder keeps only what develops and measures it.
/// </summary>
internal static class AixmlComposer
{
    public const string ComposerVariable = "LABVIEWMCP_AIXML_COMPOSER";
    public const string PartsVariable = "LABVIEWMCP_AIXML_PARTS";

    internal sealed record Setup(PyLabview.Bundle Bundle, string ComposerDirectory, string PartsDirectory);

    /// <summary>
    /// TEST HOOK: what a unit test puts in place of the interpreter, the composer and the reader, for
    /// its own async flow only (an <see cref="AsyncLocal{T}"/>, so a test running beside it keeps the
    /// real ones). With it set, <see cref="Locate"/> answers <see cref="StandInSetup"/>, and
    /// <see cref="ComposeAsync"/>, <see cref="ReadAsync"/> and <see cref="ReadPanelAsync"/> call
    /// the delegate given instead of Python - a null delegate refuses as the composer would. It took
    /// over from the fake gRPC service as the tests' LabVIEW stand-in when NI's service was removed
    /// (2026-12-21, docs/grpc-removal-plan.md); <see cref="LabViewCom.StandIn"/> is its ActiveX half.
    /// </summary>
    internal sealed class Stand
    {
        /// <summary>VI -> AIXML: (viPath, aixmlPath).</summary>
        public Func<string, string, CancellationToken, Task<Result>>? Read { get; init; }
        /// <summary>AIXML -> VI: (aixmlPath, viPath).</summary>
        public Func<string, string, CancellationToken, Task<Result>>? Compose { get; init; }
        /// <summary>A VI's controls and indicators: (viPath).</summary>
        public Func<string, (List<PanelItem>? Items, string? Problem)>? ReadPanel { get; init; }
        /// <summary>A `Call` target's file, as find_vi.py answers it: (name) -> its JSON.</summary>
        public Func<string, string>? Find { get; init; }
        /// <summary>The reader's cache stamp while the stand-in reads; never the process-wide one.</summary>
        public string ReaderStamp { get; init; } = "stand-in-reader";
    }

    internal static readonly AsyncLocal<Stand?> StandIn = new();

    /// <summary>The setup <see cref="Locate"/> answers while a <see cref="StandIn"/> is set: no file of it exists.</summary>
    internal static readonly Setup StandInSetup = new(
        new PyLabview.Bundle(@"Z:\stand-in\pylabview", @"Z:\stand-in\python.exe", @"Z:\stand-in\readRSRC.py",
                             null, null, null, null, null, null, null),
        @"Z:\stand-in\aixml-pylabview", @"Z:\stand-in\aixml-pylabview\parts");

    private static Result StandInRefusal(string what) =>
        new(false, true, $"UNSUPPORTED: the test's stand-in has no {what}", [], 0, 2);

    /// <summary>Everything the backend needs, or null with <paramref name="missing"/> naming what is not there.</summary>
    public static Setup? Locate(out string missing)
    {
        if (StandIn.Value is not null)
        {
            missing = "";
            return StandInSetup;
        }
        var bundle = PyLabview.Locate();
        if (bundle is null)
        {
            missing = PyLabview.NotProvisionedMessage();
            return null;
        }

        var composer = ComposerCandidates().FirstOrDefault(IsComposer);
        if (composer is null)
        {
            missing = "The pylabview AIXML composer was not found. Searched: " +
                      string.Join("; ", ComposerCandidates().Where(c => c.Length > 0)) +
                      $". Set {ComposerVariable} to the folder holding aixml2vi.py. It ships as " +
                      $"scripts\\{ComposerFolder} beside the exe and lives there in a source checkout.";
            return null;
        }

        var parts = PartsCandidates(composer).FirstOrDefault(IsParts);
        if (parts is null)
        {
            missing = "The composer's parts were not found - a folder holding skeleton\\skeleton.xml. " +
                      "Searched: " + string.Join("; ", PartsCandidates(composer).Where(c => c.Length > 0)) +
                      $". Set {PartsVariable} to it. They ship as scripts\\{ComposerFolder}\\parts " +
                      "beside the exe, so their absence means an incomplete install.";
            return null;
        }

        missing = "";
        return new Setup(bundle, composer, parts);
    }

    /// <summary>
    /// The composer's parts folder alone, found as <see cref="Locate"/> finds it but without the
    /// Python bundle - for a check that reads its tables with no LabVIEW and no Python (CI).
    /// </summary>
    internal static string? LocateParts() =>
        ComposerCandidates().FirstOrDefault(IsComposer) is { } composer
            ? PartsCandidates(composer).FirstOrDefault(IsParts)
            : null;

    /// <summary>The backend picture for a status tool: the server default and whether pylabview can run.</summary>
    public static System.Text.Json.Nodes.JsonObject Describe()
    {
        var serverDefault = AixmlBackend.Current;
        var setup = Locate(out var missing);
        return new System.Text.Json.Nodes.JsonObject
        {
            ["serverDefault"] = serverDefault.Name,
            ["serverDefaultSource"] = serverDefault.Source,
            ["pylabviewAvailable"] = setup is not null,
            ["composerDirectory"] = setup?.ComposerDirectory,
            ["partsDirectory"] = setup?.PartsDirectory,
            // the two releases the older-LabVIEW rules compare: below 2026 pylabview is the
            // default, and a compose for a LabVIEW older than the skeleton's stamp WARNS
            ["labviewInUse"] = AixmlBackend.LabViewInUse(),
            ["partsRelease"] = setup is null ? null : PartsRelease(setup.PartsDirectory),
            ["missing"] = setup is null ? missing : null,
            // resident Python processes behind every pylabview call (PythonWorkers);
            // LABVIEWMCP_PYTHON_WORKER=0 sends each call to a python.exe of its own again
            ["pythonWorkers"] = PythonWorkers.Enabled,
            ["pythonWorkersStarted"] = PythonWorkers.Started,
        };
    }

    private static bool IsComposer(string dir) =>
        dir.Length > 0 &&
        File.Exists(Path.Combine(dir, "aixml2vi.py")) &&
        File.Exists(Path.Combine(dir, "vi2aixml.py")) &&
        File.Exists(Path.Combine(dir, "lvheap.py"));

    private static bool IsParts(string dir) =>
        dir.Length > 0 && File.Exists(Path.Combine(dir, "skeleton", "skeleton.xml"));

    /// <summary>The composer's folder under scripts\ - experiments\aixml-without-grpc until 2026-10-12.</summary>
    internal const string ComposerFolder = "aixml-pylabview";

    /// <summary>
    /// A checkout's live copy before the one the build copied beside the exe: an edit to the Python
    /// then takes effect without a rebuild, which is how the composer has always been developed.
    /// The walk starts ABOVE the exe's folder, whose own scripts\ is that copy - and in a plugin
    /// install the only one there is.
    /// </summary>
    private static IEnumerable<string> ComposerCandidates()
    {
        yield return Environment.GetEnvironmentVariable(ComposerVariable) ?? "";
        foreach (var dir in Ancestors())
            yield return Path.Combine(dir, "scripts", ComposerFolder);
        yield return Path.Combine(AppContext.BaseDirectory, "scripts", ComposerFolder);
    }

    private static IEnumerable<string> PartsCandidates(string composer)
    {
        yield return Environment.GetEnvironmentVariable(PartsVariable) ?? "";
        yield return Path.Combine(composer, "parts");
        yield return Path.Combine(CacheDirectory.Root, "aixml-parts");
    }

    /// <summary>The folders above the exe's, nearest first - where a source checkout would be.</summary>
    private static IEnumerable<string> Ancestors()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            yield return dir.FullName;
    }

    /// <summary>
    /// What one composer run did. <see cref="Refused"/> is the composer's own named refusal;
    /// a run that neither wrote nor refused crashed, and <see cref="Message"/> is the end of its
    /// traceback.
    /// </summary>
    internal sealed record Result(bool Written, bool Refused, string Message, string[] Report,
                                  long ElapsedMs, int ExitCode, string? Warning = null)
    {
        /// <summary>Composed, and NOT put in place: LabVIEW holds the VI at the target by now.</summary>
        public (string Context, bool Modified)? HeldInMemory { get; init; }
        public int ErrorCode => Written ? 0 : Refused ? 2 : 1;
        public string Kind => Written ? "" : Refused ? "composerRefused" : "composerFailed";
    }

    /// <summary>
    /// The composer's arguments for a node composed to be moved INTO an existing VI (lvai_insert_node,
    /// heap_edit.py): parts, the LabVIEW context of <paramref name="viPath"/>, the caller's search
    /// folders and the installation's project\ folder - what <see cref="ComposeAsync"/> passes, less
    /// the release (the script writes the node in the edited file's own version) and the icon.
    /// </summary>
    internal static List<string> DonorArgs(Setup setup, string viPath, IEnumerable<string> searchFolders)
    {
        var context = LabViewContext.Resolve(viPath);
        var args = new List<string> { "--parts", setup.PartsDirectory };
        args.AddRange(ContextArgs(context));
        foreach (var search in searchFolders) { args.Add("--search"); args.Add(search); }
        foreach (var extra in ExtraSearch.Value ?? []) { args.Add("--search"); args.Add(extra); }
        if (ProjectFolderOf(context.Root) is { } project) { args.Add("--search"); args.Add(project); }
        return args;
    }

    /// <summary>
    /// AIXML -> VI. The VI is written source-only; the bundle is a temporary folder. A Call target
    /// is resolved in the VI's own folder first, then in <paramref name="searchFolders"/>.
    /// <paramref name="strict"/> composes with `--validate`: a wiring fault LabVIEW would load
    /// broken - an unwired REQUIRED subVI input, a wire no coercion fits into a fixed-type sink -
    /// is REFUSED by name instead of written and reported as a WARNING (issue #272).
    /// </summary>
    public static async Task<Result> ComposeAsync(Setup setup, string aixmlPath, string viPath,
                                                  IReadOnlyList<string> searchFolders,
                                                  int timeoutSeconds, CancellationToken ct,
                                                  bool strict = false)
    {
        if (StandIn.Value is { } stand)
            return stand.Compose is { } compose ? await compose(aixmlPath, viPath, ct) : StandInRefusal("composer");
        // the LabVIEW this VI is FOR: the one whose installation and add-ons resolve its calls, and
        // the release it is stamped as - the running one, by its -pref INI (issue #99)
        var context = LabViewContext.Resolve(viPath);
        var inUse = context.Release ?? AixmlBackend.LabViewInUse();
        var parts = PartsRelease(setup.PartsDirectory);
        var targetRelease = TargetRelease(inUse, parts);
        var (pinnedRelease, pinNote) = PinnedTarget(viPath, targetRelease ?? parts);
        if (pinnedRelease is { } pinned) targetRelease = pinned;
        var result = await ComposeCoreAsync(setup, aixmlPath, viPath, searchFolders, targetRelease,
                                            context, timeoutSeconds, ct, strict);
        return result with
        {
            Warning = Join(WarningForOlderLabView(inUse, parts), pinNote),
            Report = [.. ContextReport(context), .. result.Report],
        };
    }

    /// <summary>
    /// The LabVIEW release to write files FOR: the one in use when it is older than the parts,
    /// else null (the parts' own). LabVIEW 2025 refused every composed VI with Error 1125, "File
    /// version is later than the current LabVIEW version" - measured on a user's station
    /// 2026-10-12 - so for such a LabVIEW the composer stamps the file as that release
    /// (aixml2vi.py --lv-version: LVSR, vers, the variants' version word) and pylabview writes
    /// the release's own records.
    /// LabVIEW 2019 is included since 2026-11-23: on a user's LabVIEW 2019 (19.0f2, 32-bit) station
    /// files composed with --lv-version 19 loaded, ran and were saved by 2019 itself - plain VIs,
    /// Case and Event Structures, While/For Loops with shift registers, Formula Node, subVI calls.
    /// VIs that call CLASSES, composed as 19, load and run in LabVIEW 2026 (the class-tests suite,
    /// 2026-11-23) and carry the class-link records LabVIEW's own 2019 save of the same VI carries;
    /// loaded in LabVIEW 2019 itself they are not, which <see cref="WarningForOlderLabView"/> says.
    /// LabVIEW 2015 to 2018 since 2026-12-07: ten skeleton VIs composed with --lv-version 15 match
    /// LabVIEW's own Save for Previous 2015 of the same VIs in every version-dependent record (the
    /// one new difference, LVSR Field90, is written as 2015 writes it) and open in LabVIEW 2026 as
    /// 2015 files; no LabVIEW 2015 to 2018 has loaded one yet, which the warning says.
    /// </summary>
    internal static int? TargetRelease(int? labviewInUse, int? partsRelease) =>
        labviewInUse is { } lv && partsRelease is { } parts && lv < parts && lv >= OldestTargetRelease ? lv : null;

    /// <summary>The oldest LabVIEW the composer writes files for (2019 until 2026-12-07).</summary>
    internal const int OldestTargetRelease = 2015;

    /// <summary>
    /// The oldest LabVIEW that has LOADED a composed file itself (19.0f2, 2026-11-23). Below it a
    /// file is checked only against LabVIEW's own Save for Previous, and the answer says so.
    /// </summary>
    internal const int OldestLoadedRelease = 2019;

    /// <summary>
    /// The first release the 2019 note does not apply to: below it NI's gRPC service does not
    /// exist (so advising backend grpc leads nowhere), and class-calling VIs were measured only by
    /// loading them in LabVIEW 2026.
    /// </summary>
    internal const int FirstReleaseAfter2019Note = 2020;

    private static async Task<Result> ComposeCoreAsync(Setup setup, string aixmlPath, string viPath,
                                                       IReadOnlyList<string> searchFolders,
                                                       int? targetRelease, LabViewContext context,
                                                       int timeoutSeconds, CancellationToken ct,
                                                       bool strict = false)
    {
        var target = Path.GetFullPath(viPath);
        if (Path.GetDirectoryName(target) is { Length: > 0 } folder) Directory.CreateDirectory(folder);

        // pylabview's rebuild inside the composer had a FIXED 120 s while the call had 180 s - a
        // large cluster VI failed there (field report 2026-11-28). It gets the call's budget now,
        // less a margin so its own kill and message come before ours.
        var rebuildSeconds = Math.Max(30, timeoutSeconds - 10);
        var args = new List<string> { "--parts", setup.PartsDirectory,
            "--rebuild-timeout", rebuildSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        args.AddRange(ContextArgs(context));
        if (strict || Strict.Value) args.Add("--validate");
        if (DefaultPane.Value is { } pane)
        {
            args.Add("--default-pane");
            args.Add(pane.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (targetRelease is { } release) { args.Add("--lv-version"); args.Add((release - 2000).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        // THE ICON, written by the composer (icl8, icl4, ICON - what LabVIEW's Set VI Icon writes,
        // pixel for pixel, measured 2026-12-04): only for the VI it was drawn for, never for a
        // helper composed in the same flow
        if (Icon.Value is { } icon && File.Exists(icon.Png)
            && string.Equals(Path.GetFullPath(icon.ViPath), target, StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--icon");
            args.Add(icon.Png);
        }
        foreach (var search in searchFolders) { args.Add("--search"); args.Add(search); }
        // LabVIEW's project\ folder LAST: vendor toolkits install their scriptable VIs there -
        // Delacor's DQMH libraries among them, three levels down - and NI's converter resolves
        // those only once they are loaded, while the composer resolves by file. Measured in
        // Phase 3: 13 of the server's DQMH helpers refused only because it was not searched.
        // folders a TOOL knows its Call targets live in - a test generator names the subject's
        // folder or the class's, which NI's converter would find because they are LOADED and the
        // composer finds by file (2026-10-11)
        foreach (var extra in ExtraSearch.Value ?? [])
        {
            args.Add("--search");
            args.Add(extra);
        }
        if (ProjectFolderOf(context.Root) is { } project) { args.Add("--search"); args.Add(project); }
        // EVERY VI IS COMPOSED BESIDE ITS PLACE and put there by ViSwap, which gives it its final write time
        // first (StaleLoads.SettlePart). One THE CLIENT REGENERATES goes there in one step with a last
        // look at LabVIEW's memory: composing takes seconds, and a call beside this one can have loaded
        // the VI in them (StaleInMemoryGuard.WriteUnlessHeldAsync)
        var watch = Tools.StaleInMemoryGuard.Composing.Value;
        var watched = watch?.Paths.Contains(target) == true && File.Exists(target);
        var part = ViSwap.PartOf(target);
        args.Add("--write-to");
        args.Add(part);
        args.Add(Path.GetFullPath(aixmlPath));
        args.Add(target);

        var run = await PyLabview.RunAsync(setup.Bundle,
            Path.Combine(setup.ComposerDirectory, "aixml2vi.py"), args, timeoutSeconds, ct);

        var report = Lines(run.StdOut).Where(l => !l.StartsWith("wrote ", StringComparison.Ordinal)).ToArray();
        if (run.ExitCode == 0 && File.Exists(part))
        {
            try
            {
                if (!watched)
                {
                    ViSwap.Into(part, target);
                    return new Result(true, false, "No Error", report, run.ElapsedMs, 0);
                }
                var held = await Tools.StaleInMemoryGuard.WriteUnlessHeldAsync(target, watch!.Since,
                    () => ViSwap.Into(part, target), timeoutSeconds, ct, Tools.StaleInMemoryGuard.ReleaseWait);
                return held is null
                    ? new Result(true, false, "No Error", report, run.ElapsedMs, 0)
                    : new Result(false, false, Tools.StaleInMemoryGuard.LoadedMeanwhile(held.Value), report, run.ElapsedMs, 0)
                        { HeldInMemory = held };
            }
            finally { ViSwap.TryDelete(part); }
        }

        var refusal = Lines(run.StdErr).FirstOrDefault(l => l.StartsWith("UNSUPPORTED:", StringComparison.Ordinal));
        return refusal is not null
            ? new Result(false, true, refusal["UNSUPPORTED:".Length..].Trim(), report, run.ElapsedMs, run.ExitCode)
            : new Result(false, false, Tail(run.StdErr, run.StdOut), report, run.ElapsedMs, run.ExitCode);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int?> PartsReleases = new();

    /// <summary>
    /// The LabVIEW release the parts were cut from - the skeleton's own `vers` block, Major 26 for
    /// 2026 - or null when no skeleton can be read. Read, not assumed: parts harvested from another
    /// installation carry that installation's release.
    /// </summary>
    internal static int? PartsRelease(string partsDirectory) =>
        PartsReleases.GetOrAdd(Path.GetFullPath(partsDirectory), dir =>
        {
            try
            {
                using var stream = File.OpenRead(Path.Combine(dir, "skeleton", "skeleton.xml"));
                var major = System.Xml.Linq.XDocument.Load(stream).Descendants("vers")
                    .SelectMany(v => v.Descendants("Version"))
                    .Select(v => (string?)v.Attribute("Major")).FirstOrDefault();
                return int.TryParse(major, out var m) && m is > 0 and < 100 ? 2000 + m : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                           or System.Xml.XmlException)
            {
                return null;
            }
        });

    /// <summary>
    /// A NOTE for a LabVIEW OLDER than the parts, or null. Since 2026-10-12 such a VI is written AS
    /// that release (<see cref="TargetRelease"/>): LabVIEW 2026 loads and runs the suite composed
    /// as 2020, 2021, 2023, 2024 and 2025 files, and a VI LabVIEW 2025 itself saved carries the
    /// same stamps. The parts are still heap fragments cut from LabVIEW 2026 VIs, and that the
    /// older LabVIEW itself reads every one of them has not been measured on that LabVIEW.
    /// </summary>
    /// <summary>
    /// The release a project PINS for this VI (NI.LV.All.SaveVersion), when it is older than the one
    /// the composer would write - the field reports' first gap (projects pinned to 21.0 and 18.0). A VI a
    /// project lists, or a library it lists owns, takes that project's pin; a NEW VI takes the pin
    /// every project in the folders above it agrees on. The composer writes no older than LabVIEW
    /// 2015 (2019 until 2026-12-07), so an older pin is reported instead of honoured. Null release
    /// with no note: no pin.
    /// </summary>
    internal static (int? Release, string? Note) PinnedTarget(string viPath, int? wouldWrite)
    {
        // an explicit release beats every pin: the file this composition becomes part of is
        // already in that version (lvai_add_class_field's private data control, 2026-12-07)
        if (WriteRelease.Value is { } forced)
            return (wouldWrite is { } w && forced >= w) || forced < OldestTargetRelease ? (null, null) : (forced, null);
        viPath = PinPath.Value ?? viPath;
        var pin = SaveVersions.PinFor(viPath);
        if (pin is null && TargetProject.Value is { } named && File.Exists(named))
        {
            // the project the caller named decides for a VI it does not list (yet) - also one that
            // exists already, since a regeneration of an unlisted VI is the same case
            if (SaveVersions.Pinned(named) is not { } own) return (null, null);
            pin = (named, own);
        }
        pin ??= File.Exists(viPath) ? null : SaveVersions.PinAbove(viPath);
        if (pin is not { } p || SaveVersions.Release(p.Version) is not { } release) return (null, null);
        if (wouldWrite is { } would && release >= would) return (null, null);
        return release >= OldestTargetRelease
            ? (release, $"{p.Project} pins save version {p.Version}, so this VI was written as a LabVIEW " +
                        $"{release} file. A step that SAVES it through a newer LabVIEW writes that LabVIEW's " +
                        "version again (saveVersionCheck reports it)." + NotLoadedNote(release))
            : (null, $"{p.Project} pins save version {p.Version}, older than the oldest the composer writes " +
                     $"(LabVIEW {OldestTargetRelease}), so this VI is NOT in the project's version - re-save it " +
                     "through the project in a LabVIEW that reads it, or compose it there.");
    }

    private static string? Join(string? a, string? b) =>
        a is null ? b : b is null ? a : a + " " + b;

    /// <summary>
    /// For a target below <see cref="OldestLoadedRelease"/>: that no such LabVIEW has loaded a
    /// composed file yet, and which features the composer refuses for it. Empty otherwise.
    /// </summary>
    internal static string NotLoadedNote(int release) =>
        release < OldestLoadedRelease
            ? $" No LabVIEW {release} has loaded a composed file yet: LabVIEW {release - 2000}.0 files " +
              "were checked against LabVIEW's own Save for Previous of the same VIs (2015, 2026-12-07) " +
              "and open in LabVIEW 2026. Features newer than the target are refused - maps and sets " +
              "before 2019, malleable VIs before 2017, channel wires before 2016."
            : "";

    internal static string? WarningForOlderLabView(int? labviewInUse, int? partsRelease) =>
        labviewInUse is { } lv && partsRelease is { } parts && lv < parts
            ? TargetRelease(lv, parts) is null
                ? $"LabVIEW {lv} is in use and the composer writes files for LabVIEW " +
                  $"{OldestTargetRelease} and later only, so this VI carries the LabVIEW {parts} " +
                  $"stamp, which LabVIEW {lv} refuses (Error 1125)."
                : $"LabVIEW {lv} is in use, so the VI was written as a LabVIEW {lv} file - version " +
                  "stamps and version-dependent records rewritten. Its parts were cut from LabVIEW " +
                  $"{parts} VIs; if LabVIEW {lv} still refuses it, quote its error" +
                  (lv < FirstReleaseAfter2019Note
                      ? (lv < OldestLoadedRelease
                            ? "." + NotLoadedNote(lv)
                            : $". A VI that uses a LabVIEW class was verified as a LabVIEW {lv} file by " +
                              $"running it in LabVIEW {parts} and against LabVIEW's own {lv} save, not yet " +
                              $"in LabVIEW {lv} itself.")
                      : ".")
            : null;

    /// <summary>VI -> AIXML, written to <paramref name="aixmlPath"/>.</summary>
    public static async Task<Result> ReadAsync(Setup setup, string viPath, string aixmlPath,
                                               int timeoutSeconds, CancellationToken ct)
    {
        var target = Path.GetFullPath(aixmlPath);
        if (Path.GetDirectoryName(target) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        if (File.Exists(target)) File.Delete(target);   // so a stale file cannot read as success
        if (StandIn.Value is { } stand)
            return stand.Read is { } read ? await read(viPath, target, ct) : StandInRefusal("reader");

        var context = LabViewContext.Resolve(viPath);
        var run = await PyLabview.RunAsync(setup.Bundle,
            Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [.. ContextArgs(context), Path.GetFullPath(viPath), target], timeoutSeconds, ct);

        return run.ExitCode == 0 && File.Exists(target)
            ? new Result(true, false, "No Error", ContextReport(context), run.ElapsedMs, 0)
            : new Result(false, false, Tail(run.StdErr, run.StdOut), ContextReport(context), run.ElapsedMs, run.ExitCode);
    }

    /// <summary>What <see cref="FindAsync"/> answers: the file and its full `Call` target, or why there is none.</summary>
    /// <param name="Others">Files of the same name that are NOT this target.</param>
    /// <param name="Similar">Names of the installation holding every word of the one asked for.</param>
    internal sealed record Found(string? Path, string? Target, string[] Others, string? Error, string[] Similar);

    /// <summary>
    /// Which file a `Call` target names, found as the composer finds it (find_vi.py over resolve.py), so what
    /// this answers is what a Call of that name links. About 1 s the first time, the installation's index after that.
    /// </summary>
    public static async Task<Found> FindAsync(Setup setup, string target, int timeoutSeconds, CancellationToken ct)
    {
        static string[] Names(System.Text.Json.Nodes.JsonNode? list) =>
            list is System.Text.Json.Nodes.JsonArray a ? [.. a.Select(n => (string?)n ?? "")] : [];

        string output;
        if (StandIn.Value is { } stand)
            output = stand.Find?.Invoke(target) ?? """{"error": "the test's stand-in finds no VI"}""";
        else
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "find_vi.py"),
                [.. ContextArgs(LabViewContext.Resolve(null)), target], timeoutSeconds, ct);
            if (run.ExitCode != 0) return new(null, null, [], Tail(run.StdErr, run.StdOut), []);
            output = run.StdOut;
        }

        try
        {
            var o = System.Text.Json.Nodes.JsonNode.Parse(output)!;
            return new((string?)o["path"], (string?)o["target"], Names(o["others"]), (string?)o["error"],
                       Names(o["similar"]));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
        {
            return new(null, null, [], $"find_vi.py answered no JSON: {output}", []);
        }
    }

    /// <summary>
    /// The LabVIEW the composer and reader resolve against (issue #99): its installation and the
    /// LVAddons locations its INI names, the default root when it names none. An EMPTY
    /// --addon-locations is "no add-ons" (LVAddons.Enabled=False).
    /// </summary>
    internal static IEnumerable<string> ContextArgs(LabViewContext context)
    {
        if (context.Root is { } root) { yield return "--labview-root"; yield return root; }
        yield return "--addon-locations";
        yield return context.AddonsEnabled ? string.Join(';', context.AddonLocations) : "";
    }

    /// <summary>
    /// A report line naming the context - only when it is not the plain default (one LabVIEW, the
    /// default root) or something about it needs saying, so an ordinary answer does not grow.
    /// </summary>
    internal static string[] ContextReport(LabViewContext context) =>
        context.OnlyDefaultLocations && context.Notes.Count == 0
            ? []
            : [$"labview context: {context.ExePath ?? "none"} ({context.Source}" +
               (context.PrefFile is null ? "" : $", -pref {context.PrefFile}") + "), add-ons from " +
               (context.AddonsEnabled ? string.Join("; ", context.AddonLocations) : "nowhere (LVAddons.Enabled=False)") +
               (context.Notes.Count == 0 ? "" : " - " + string.Join(" ", context.Notes))];

    /// <summary>
    /// One front-panel object: its label, its AIXML type, and whether it is an indicator.
    /// <paramref name="InputType"/> is the type a value written INTO it converts by, where that
    /// differs (<see cref="RingInputType"/>); <see cref="SetType"/> picks it.
    /// </summary>
    /// <param name="Ctl">The typedef .ctl a bound instance names (the reader's `ctl=`), whose current
    /// type the reader read: a change of that file changes this item (PanelCache checks it).</param>
    /// <param name="EmbeddedType">Where <paramref name="Ctl"/> defines a type other than the copy the VI
    /// saved (the reader's `typedef ... status="drift"`): that saved copy's type. LabVIEW uses the
    /// .ctl's type for a VI that still follows it and keeps this one for a VI DISCONNECTED from it -
    /// run while the .ctl was a Control (2026-12-15). The file does not say which.</param>
    internal sealed record PanelItem(string Name, string Type, bool Indicator, string? InputType = null, string? Ctl = null,
                                     string? EmbeddedType = null)
    {
        internal string SetType => InputType ?? Type;
    }

    /// <summary>
    /// The LABEL behind an exported `_name`, as LabVIEW and ActiveX know the control: a doubled
    /// backslash back to one, `\3A` and `\2C` back to ':' and ','. The reader writes names as NI's
    /// exporter does since 2026-10-15, and the run route sets a control by this name over ActiveX,
    /// where `attribute? (F\3A entity)` matches nothing.
    /// </summary>
    internal static string LabelOf(string exported) =>
        System.Text.RegularExpressions.Regex.Replace(exported, @"\\\\|\\([0-9A-Fa-f]{2})",
            m => m.Value == @"\\" ? @"\" : ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    /// <summary>
    /// The type a value written INTO a ring converts by, or null. A RING's items are not in its type - the reader
    /// writes <c>type="uint16" style="Ring" items="Int16,Int32,Float" values="[1,2,3]"</c> - so they are
    /// folded into a RING spelling, <c>ring uint16{Int16=1,Int32=2,Float=3}</c> (no `values`: the indices),
    /// which <see cref="ComValues.FromText"/> takes as an item NAME, written as that item's VALUE, or as any
    /// number of the ring's base type; what is READ from it stays a number.
    /// Until 2026-12-19 only a ring whose values are its indices was folded, as <c>uint16{Off,Slow}</c>
    /// like an enum: it then refused every number past its last saved item - a ring whose list is filled
    /// at run time (a port list) is saved with one item - and a ring with other values took no name
    /// (issue #263).
    /// </summary>
    internal static string? RingInputType(System.Xml.Linq.XElement e)
    {
        var type = (string?)e.Attribute("type") ?? "";
        if ((string?)e.Attribute("style") != "Ring" || (string?)e.Attribute("items") is not { Length: > 0 } items
            || type.Contains('{', StringComparison.Ordinal))
            return null;
        var names = items.Split(',');
        var values = Enumerable.Range(0, names.Length).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if ((string?)e.Attribute("values") is { } listed)
        {
            var parts = listed.Trim().TrimStart('[').TrimEnd(']').Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != names.Length) return null;
            values = parts;
        }
        return $"ring {type}{{{string.Join(",", names.Select((n, i) => $"{n}={values[i]}"))}}}";
    }

    /// <summary>
    /// A VI's controls and indicators, read from the FILE by vi2aixml.py - ActiveX can set and get
    /// a control by name but cannot list them, so this is what the COM run route asks instead.
    /// Null with <paramref name="problem"/> when the reader failed.
    /// </summary>
    public static async Task<(List<PanelItem>? Items, string? Problem)> ReadPanelAsync(
        Setup setup, string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (StandIn.Value is { } stand)
            return stand.ReadPanel is { } panel ? panel(viPath) : (null, "the test's stand-in has no panel reader");
        // the same file read again answers the same: a helper run asked this before every run and
        // it was most of the call (PanelCache)
        // the panel's types come from the reader, which resolves typedef links in the LabVIEW in
        // use - so that LabVIEW is part of the entry (since 2026-12-07, after issue #178)
        // `|ring` since 2026-12-08: entries made before that day carry a ring's bare integer type
        // `|ring2` since 2026-12-19: entries made before that day fold a ring like an enum (issue #263)
        // `|ctl` since 2026-12-15: entries made before that day did not watch the typedefs they read
        // `|drift` the same day: entries before it carry no EmbeddedType
        var stamp = AixmlExportStore.ReaderStamp() is { } reader
            ? reader + "|lv@" + LabViewContext.Current().CacheKey + "|ring2|ctl|drift"
            : null;
        if (PanelCache.TryGet(viPath, stamp) is { } cached) return (cached, null);
        var scratch = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "panel-read",
                                   Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            var read = await ReadAsync(setup, viPath, scratch, timeoutSeconds, ct);
            if (!read.Written) return (null, read.Message);
            var document = XmlFile.Load(scratch);
            var root = document.Root;
            var drifted = DriftedTypedefs(document);
            var items = root?.Descendants()
                .Where(e => e.Name.LocalName is "Control" or "Indicator")
                .Select(e => new PanelItem(LabelOf((string?)e.Attribute("_name") ?? ""),
                                           (string?)e.Attribute("type") ?? "",
                                           e.Name.LocalName == "Indicator", RingInputType(e),
                                           e.Attribute("ctl") is { } ctl ? LabelOf(ctl.Value) : null,
                                           e.Attribute("ctl") is { } bound
                                               && drifted.TryGetValue(Path.GetFileName(LabelOf(bound.Value)), out var old)
                                               ? old : null))
                .Where(i => i.Name.Length > 0)
                .ToList() ?? [];
            PanelCache.Put(viPath, stamp, items);
            return (items, null);
        }
        finally
        {
            try { File.Delete(scratch); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// {.ctl file name: the type of the copy the VI saved} for every linked typedef the reader found
    /// DRIFTED - `&lt;?lvmcp typedef name="Lib.lvlib:Mode.ctl" status="drift" embedded="uint16{A,B}"?&gt;`
    /// after the VI. Keyed by file name, as an instance's `ctl=` names a path; a name two drifted
    /// typedefs share is left out rather than guessed.
    /// </summary>
    internal static Dictionary<string, string> DriftedTypedefs(System.Xml.Linq.XDocument document)
    {
        var found = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pi in document.Nodes().OfType<System.Xml.Linq.XProcessingInstruction>())
        {
            if (pi.Target != "lvmcp" || !pi.Data.StartsWith("typedef ", StringComparison.Ordinal)) continue;
            var attrs = System.Text.RegularExpressions.Regex.Matches(pi.Data, "(\\w+)=\"([^\"]*)\"")
                .ToDictionary(m => m.Groups[1].Value, m => System.Net.WebUtility.HtmlDecode(m.Groups[2].Value));
            if (attrs.GetValueOrDefault("status") != "drift"
                || attrs.GetValueOrDefault("embedded") is not { Length: > 0 } embedded
                || attrs.GetValueOrDefault("name") is not { Length: > 0 } name) continue;
            var file = name[(name.LastIndexOf(':') + 1)..];
            found[file] = found.ContainsKey(file) ? null : embedded;
        }
        return found.Where(kv => kv.Value is not null)
                    .ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The installation's project\ folder, looked up once; null when there is none.</summary>
    /// <summary>
    /// Extra folders the composer searches for Call targets in this async flow. What "loaded in
    /// LabVIEW" is to NI's converter, a folder named here is to the composer, which resolves by
    /// FILE: a test generator's direct route sets the subject's folder (or the class's) instead
    /// of opening anything.
    /// </summary>
    public static readonly AsyncLocal<string[]?> ExtraSearch = new();

    /// <summary>
    /// The .lvproj the CALLER named for this VI (a generating tool's projectPath) in this async
    /// flow. A VI no project lists yet takes ITS pin before the folders' (<see cref="PinnedTarget"/>):
    /// the week test of 2026-11-30 generated into a project pinned to 20.0 and got a 26.0 file,
    /// because the VI was listed only afterwards and the project above it pinned 26.0.
    /// </summary>
    public static readonly AsyncLocal<string?> TargetProject = new();

    /// <summary>
    /// The file whose pin decides the release of what the composer writes in this async flow, when
    /// that is not the composed VI itself: lvai_create_typedef's file route composes a carrier in a
    /// scratch folder and turns it into the .ctl, which must come out in the .ctl's project's
    /// version (2026-12-06).
    /// </summary>
    public static readonly AsyncLocal<string?> PinPath = new();

    /// <summary>
    /// The release the composer writes in this async flow, whatever any project pins, or null to
    /// follow the pins. For a composition grafted into a file that is already saved in a version
    /// other than its project's pin: NI's class provider writes the private data control in the
    /// RUNNING LabVIEW's version even in a pinned project, and lvai_add_class_field's file route,
    /// composing at the pin, refused every such class as `versionMismatch` (acceptance F4,
    /// 2026-12-07). A release newer than the composer writes, or older than
    /// <see cref="OldestTargetRelease"/>, is not honoured (the composer's own then).
    /// </summary>
    public static readonly AsyncLocal<int?> WriteRelease = new();

    /// <summary>
    /// The connector pane PATTERN a new VI is composed on in this async flow (`--default-pane`),
    /// or null for the composer's own. lvai_generate_vi sets its `panePattern` here, so the VI is
    /// written on that pattern instead of repaired onto it afterwards: a class method composed as
    /// its member was read by LabVIEW (execState) while still on 4833, its class kept that copy
    /// in memory, and the next LabVIEW save wrote 4833 back over the repair (2026-11-29).
    /// </summary>
    public static readonly AsyncLocal<int?> DefaultPane = new();

    /// <summary>
    /// Whether every compose in this async flow refuses a wiring fault LabVIEW would load broken
    /// (`--validate`) instead of writing the VI and listing it: lvai_generate_vi and
    /// lvai_generate_vis set it from their `strict` (issue #272), so nothing is written for it.
    /// </summary>
    public static readonly AsyncLocal<bool> Strict = new();

    /// <summary>
    /// The 32x32 PNG the composer writes as the icon of <c>ViPath</c> in this async flow
    /// (`--icon`). lvai_generate_vi sets it, so the icon needs no LabVIEW save - which would write
    /// the running LabVIEW's version over a VI kept for an older one, and brought compiled code in.
    /// A VI composed in the same flow under another path (a helper) does not get it.
    /// </summary>
    public static readonly AsyncLocal<(string ViPath, string Png)?> Icon = new();

    /// <summary>The composer report line that says the icon was written.</summary>
    internal const string IconWrittenReport = "icon written from ";

    /// <summary>The composer report line of the constant tidy.</summary>
    internal const string TidyReport = "constants tidied: ";

    /// <summary>The project\ folder of that LabVIEW's installation, or null - the context's, not
    /// the newest installed one's, which a LabVIEW 2024 beside a 2026 would not be.</summary>
    private static string? ProjectFolderOf(string? labviewRoot)
    {
        try
        {
            var folder = labviewRoot is null ? null : Path.Combine(labviewRoot, "project");
            return folder is not null && Directory.Exists(folder) ? folder : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The last lines of a failed run - a Python traceback ends with the line that matters.</summary>
    private static string Tail(string stderr, string stdout)
    {
        var lines = Lines(stderr).ToArray();
        if (lines.Length == 0) lines = Lines(stdout).ToArray();
        return lines.Length == 0 ? "the composer exited without a message"
                                 : string.Join(" | ", lines.TakeLast(4));
    }
}
