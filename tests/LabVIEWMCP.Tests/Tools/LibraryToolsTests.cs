using System.Text.Json.Nodes;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// What <c>lvai_add_to_library</c> refuses, and what it names an item by default.
///
/// EVERY CHECK HERE RUNS BEFORE LABVIEW, and each test asserts the refusal the guard answers before
/// any LabVIEW step. That matters more here than usual - <c>AddItem</c> runs against a
/// library LabVIEW holds OPEN, and there is no clean undo for a half-added one.
///
/// THE POSITIVE PATHS ARE TESTED THROUGH A REFUSAL, deliberately. The name and type defaults cannot
/// be observed without running the helper, so each is aimed at an item the library ALREADY holds:
/// that refusal sits AFTER both defaults have been applied, so reaching it proves they worked, and
/// its `detail` carries the derived name back.
/// </summary>
public class LibraryToolsTests
{
    /// <summary>
    /// A library and the files around it. URLs in a <c>.lvlib</c> are relative to the
    /// <c>.lvlib</c> ITSELF treated as a directory, which is why they climb one level.
    /// </summary>
    private sealed class Tree : IDisposable
    {
        public string Root { get; }
        public string LibraryPath { get; }
        public string PumpClass { get; }
        public string LogVi { get; }
        public string OddFile { get; }
        public string SpareClass { get; }

        public Tree()
        {
            Root = Directory.CreateTempSubdirectory("add-to-library").FullName;
            var lib = Path.Combine(Root, "Lib");
            Directory.CreateDirectory(Path.Combine(lib, "Pump"));

            PumpClass = Path.Combine(lib, "Pump", "Pump.lvclass");
            LogVi = Path.Combine(lib, "Log.vi");
            OddFile = Path.Combine(lib, "Note.foo");
            SpareClass = Path.Combine(lib, "Pump", "Spare.lvclass");
            foreach (var f in new[] { PumpClass, LogVi, OddFile, SpareClass })
                File.WriteAllText(f, "not a real LabVIEW file");

            LibraryPath = Path.Combine(lib, "Thing.lvlib");
            // Log.vi sits INSIDE the folder, so the tests can tell a root item from a nested one.
            File.WriteAllText(LibraryPath, """
            <?xml version='1.0' encoding='UTF-8'?>
            <Library LVVersion="26008000">
            	<Property Name="NI.Lib.Version" Type="Str">1.0.0.0</Property>
            	<Item Name="Messages" Type="Folder">
            		<Item Name="Log.vi" Type="VI" URL="../Log.vi"/>
            	</Item>
            	<Item Name="Pump.lvclass" Type="LVClass" URL="../Pump/Pump.lvclass"/>
            	<Item Name="Note.foo" Type="VI" URL="../Note.foo"/>
            </Library>
            """);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
        }
    }

    private static JsonObject Add(string libraryPath, string itemsJson, string? folder = null) =>
        (JsonObject)JsonNode.Parse(new LibraryTools()
            .AddToLibraryAsync(libraryPath, itemsJson, folder)
            .GetAwaiter().GetResult())!;

    private static string Items(params string[] paths) =>
        "[" + string.Join(",", paths.Select(p =>
            $"{{\"path\":{System.Text.Json.JsonSerializer.Serialize(p)}}}")) + "]";

    private static string? Kind(JsonObject answer) => answer["errorKind"]?.GetValue<string>();

    [Fact]
    public void AMissingLibraryIsRefusedAndTheCreatorIsNamed()
    {
        using var tree = new Tree();
        var answer = Add(Path.Combine(tree.Root, "Nope.lvlib"), Items(tree.SpareClass));

        Assert.Equal("libraryMissing", Kind(answer));
        // Refusing without saying where to go just moves the caller's cost.
        Assert.Contains("lvai_create_library", answer["error"]!.GetValue<string>());
    }

    [Fact]
    public void APathThatIsNotALibraryIsRefused()
    {
        using var tree = new Tree();
        Assert.Equal("notALibrary", Kind(Add(tree.PumpClass, Items(tree.SpareClass))));
    }

    [Fact]
    public void AnEmptyListIsRefusedRatherThanReportedAsSuccess()
    {
        using var tree = new Tree();
        Assert.Equal("badArguments", Kind(Add(tree.LibraryPath, "[]")));
    }

    [Fact]
    public void AnUnknownItemKeyIsRefusedByNameAndNamesTheArgument()
    {
        using var tree = new Tree();
        var json = $$"""[{"path":"{{tree.SpareClass.Replace("\\", "\\\\")}}","kind":"LVClass"}]""";

        var answer = Add(tree.LibraryPath, json);

        Assert.Equal("badArguments", Kind(answer));
        var message = answer["error"]!.GetValue<string>();
        Assert.Contains("kind", message);
        // The shared checker took a hardcoded "casesJson" until this tool needed it; naming the
        // argument the caller actually passed is the whole reason it grew a parameter.
        Assert.Contains("itemsJson[0]", message);
    }

    [Fact]
    public void AnItemWhoseFileIsMissingIsRefusedBeforeAnythingIsAdded()
    {
        using var tree = new Tree();
        var answer = Add(tree.LibraryPath, Items(Path.Combine(tree.Root, "Ghost.lvclass")));

        Assert.Equal("itemFileMissing", Kind(answer));
    }

    [Fact]
    public void TheSamePathTwiceIsRefused()
    {
        using var tree = new Tree();
        Assert.Equal("badArguments",
            Kind(Add(tree.LibraryPath, Items(tree.SpareClass, tree.SpareClass))));
    }

    [Fact]
    public void AnExtensionWithNoKnownTypeIsRefusedRatherThanGuessed()
    {
        using var tree = new Tree();
        // Note.foo IS listed in the library, so reaching typeNotDerivable also proves the type
        // check runs BEFORE the already-there one - the caller is told the fixable thing first.
        var answer = Add(tree.LibraryPath, Items(tree.OddFile));

        Assert.Equal("typeNotDerivable", Kind(answer));
        Assert.Contains(".foo", answer["error"]!.GetValue<string>());
    }

    /// <summary>The week test of 2026-11-30: lvai_create_library refused Mode.ctl in itemsJson.</summary>
    [Theory]
    [InlineData(@"C:\p\Mode.ctl", "VI")]
    [InlineData(@"C:\p\Log.vi", "VI")]
    [InlineData(@"C:\p\Pump.lvclass", "LVClass")]
    [InlineData(@"C:\p\Note.foo", null)]
    public void ATypedefIsAVIItemByItsExtension(string path, string? type) =>
        Assert.Equal(type, LibraryTools.TypeFor(path));

    [Fact]
    public void AnExplicitTypeCarriesAnExtensionThatCouldNotBeDerived()
    {
        using var tree = new Tree();
        var json = $$"""[{"path":"{{tree.OddFile.Replace("\\", "\\\\")}}","type":"VI"}]""";

        // Past the type guard now, so it lands on the next one instead.
        Assert.Equal("itemAlreadyInLibrary", Kind(Add(tree.LibraryPath, json)));
    }

    [Fact]
    public void AnItemTheLibraryAlreadyHoldsIsRefusedAndTheDerivedNameComesBack()
    {
        using var tree = new Tree();
        var answer = Add(tree.LibraryPath, Items(tree.PumpClass));

        Assert.Equal("itemAlreadyInLibrary", Kind(answer));
        // No `name` was passed, so this pins the default: the file's own name, as NI writes it.
        Assert.Equal("Pump.lvclass", answer["detail"]!["name"]!.GetValue<string>());
        Assert.Contains("Log.vi",
            answer["detail"]!["itemsAlreadyThere"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void AViAlreadyHeldIsRecognisedThroughItsDerivedType()
    {
        using var tree = new Tree();
        // A .vi reaches the already-there guard, which sits after the type guard - so its type was
        // derived without being told.
        Assert.Equal("itemAlreadyInLibrary", Kind(Add(tree.LibraryPath, Items(tree.LogVi))));
    }

    [Fact]
    public void AFolderThatIsNotInTheLibraryIsRefusedAndTheRealOnesAreNamed()
    {
        using var tree = new Tree();

        var answer = Add(tree.LibraryPath, Items(tree.SpareClass), folder: "Nachrichten");

        // NI's own AddItem would put it at the ROOT instead and say nothing, which is the one
        // outcome nobody checks for - so this is refused before LabVIEW is touched.
        Assert.Equal("folderNotInLibrary", Kind(answer));
        Assert.Contains("Messages",
            answer["detail"]!["foldersInLibrary"]!.AsArray().Select(f => f!.GetValue<string>()));
    }

    /// <summary>
    /// The gap report of 2026-12-14: a DQMH library holds `Requests` at its root AND under
    /// `Public API`, and lvai_add_to_library put an item into the nested one in silence while
    /// lvai_move_to_folder refused the same name. The fixture is a DQMH module's own .lvlib
    /// (ATM_DQMH_Cold_10, Account Manager).
    /// </summary>
    [Fact]
    public void ABareFolderNameTwoFoldersShareIsRefusedAndAPathPicksOne()
    {
        using var tree = new Tree();
        var lib = Path.Combine(tree.Root, "Lib", "Account Manager.lvlib");
        File.Copy(Infra.OwnerHousekeepingTests.Fixture("DQMH Account Manager.lvlib"), lib);
        var deposit = Path.Combine(tree.Root, "Lib", "Deposit.vi");   // listed under Public API/Requests
        File.WriteAllText(deposit, "not a real LabVIEW file");

        var ambiguous = Add(lib, Items(tree.SpareClass), folder: "Requests");
        Assert.Equal("folderAmbiguous", Kind(ambiguous));
        var paths = ambiguous["detail"]!["folders"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
        Assert.Contains("Public API/Requests", paths);
        Assert.Contains("Requests", paths);
        Assert.Contains("Public API/Requests", ambiguous["error"]!.GetValue<string>());

        // a path - nested, or the root's own with a leading slash - passes the folder guard: the
        // already-there refusal comes after it
        Assert.Equal("itemAlreadyInLibrary", Kind(Add(lib, Items(deposit), folder: "Public API/Requests")));
        Assert.Equal("itemAlreadyInLibrary", Kind(Add(lib, Items(deposit), folder: "public api\\requests")));
        Assert.Equal("itemAlreadyInLibrary", Kind(Add(lib, Items(deposit), folder: "/Requests")));
        Assert.Equal("folderNotInLibrary", Kind(Add(lib, Items(deposit), folder: "Public API/Nope")));
        Assert.Equal("badArguments", Kind(Add(lib, Items(deposit), folder: "Public API//Requests")));

        // a CLASS always goes through LabVIEW: closing the project cannot help it, so the refusal
        // names the route that does (2026-12-15, PCTests2's Jobs/Types beside Core/Types)
        var shared = Add(lib, Items(tree.SpareClass), folder: "Public API/Requests");
        Assert.Equal("folderPathNeedsFileRoute", Kind(shared));
        Assert.Contains("lvai_move_to_folder", shared["error"]!.GetValue<string>());
        Assert.DoesNotContain("call again", shared["error"]!.GetValue<string>());
    }

    [Fact]
    public void AFolderThatExistsPassesTheGuard()
    {
        using var tree = new Tree();

        // Reaching the already-there refusal proves the folder guard let this through; the folder
        // check runs before it.
        Assert.Equal("itemAlreadyInLibrary",
            Kind(Add(tree.LibraryPath, Items(tree.PumpClass), folder: "Messages")));
    }

    [Fact]
    public void AnItemNESTEDInAFolderStillCountsAsHeld()
    {
        using var tree = new Tree();

        // Log.vi is inside the folder, not at the root. A reader that only looked at the root
        // would offer to add it a second time.
        Assert.Equal("itemAlreadyInLibrary", Kind(Add(tree.LibraryPath, Items(tree.LogVi))));
    }

    [Fact]
    public void NoFolderMEANSNOFOLDERINPUT_NotAnEmptyOne()
    {
        var inputs = LibraryTools.HelperInputs(
            @"C:\p\Thing.lvlib", "Log.vi", @"C:\p\Log.vi", "VI", folder: null);

        // THE ROOT PATH IS THE DEFAULT AND IT WAS BROKEN FOR A DAY. The runner pairs control
        // names with values BY POSITION and refuses an empty value outright, so a `folder` sent
        // as "" failed the call before LabVIEW ran - and every `AddItem` step still read green,
        // with only `verify.missing` disagreeing. Measured 2026-09-17 adding `Append To Log.vi`
        // to `Lampe.lvlib`, in the same session where three items had just gone INTO a folder.
        Assert.False(inputs.ContainsKey("folder"));
        Assert.Equal("Log.vi", inputs["item name"]!.GetValue<string>());
    }

    [Fact]
    public void AFolderIsPassedThroughVerbatim()
    {
        // The control arm: without it, a builder that dropped the folder ALWAYS would pass the
        // test above and break the feature this parameter exists for.
        var inputs = LibraryTools.HelperInputs(
            @"C:\p\Thing.lvlib", "Msg.lvclass", @"C:\p\Msg.lvclass", "LVClass",
            folder: "Messages for this Actor");

        Assert.Equal("Messages for this Actor", inputs["folder"]!.GetValue<string>());
    }

    [Fact]
    public void AVirtualFolderIsNotMistakenForAnItem()
    {
        using var tree = new Tree();
        var answer = Add(tree.LibraryPath, Items(tree.PumpClass));

        // "Messages" is a Folder; listing it as a member would make a real item called Messages.vi
        // look like a duplicate.
        Assert.DoesNotContain("Messages",
            answer["detail"]!["itemsAlreadyThere"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    // ---------------------------------------------------------------- callers outside the items

    /// <summary>
    /// The real files of the 2026-11-23 reproduction: <c>Cls.lvclass</c> with its static member
    /// <c>Touch.vi</c>, and <c>C.vi</c> outside it, which calls Touch on a class constant. Adding the
    /// class to a library with C.vi NOT loaded left C.vi eBad; loading it first and saving it after
    /// kept it execState 1. <c>A.vi</c> and its caller <c>B.vi</c> are the plain-VI pair.
    /// </summary>
    private static string CopyRelinkFixture()
    {
        var source = Path.Combine(LabVIEWMcp.Tests.Support.RepoTree.Root,
            "tests", "LabVIEWMCP.Tests", "Fixtures", "library-relink");
        var root = Directory.CreateTempSubdirectory("library-relink").FullName;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(root, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return root;
    }

    /// <summary>
    /// A minimal .lvproj in <paramref name="root"/> listing <paramref name="own"/> as the project's
    /// items and <paramref name="dependencies"/> under Dependencies - paths relative to root, URLs
    /// relative to the .lvproj treated as a directory, as LabVIEW writes them.
    /// </summary>
    private static string WriteProject(string root, string[] own, string[]? dependencies = null)
    {
        static string Entry(string rel) =>
            $"<Item Name=\"{Path.GetFileName(rel)}\" Type=\"{(rel.EndsWith(".lvclass") ? "LVClass" : "VI")}\" " +
            $"URL=\"../{rel.Replace('\\', '/')}\"/>";
        var project = Path.Combine(root, "P.lvproj");
        File.WriteAllText(project,
            "<?xml version='1.0' encoding='UTF-8'?>\n<Project Type=\"Project\" LVVersion=\"26008000\">\n" +
            "<Item Name=\"My Computer\" Type=\"My Computer\">\n" +
            string.Join("\n", own.Select(Entry)) +
            "\n<Item Name=\"Dependencies\" Type=\"Dependencies\">" +
            string.Join("\n", (dependencies ?? []).Select(Entry)) + "</Item>\n" +
            "<Item Name=\"Build Specifications\" Type=\"Build\"/>\n</Item>\n</Project>\n");
        return project;
    }

    /// <summary>
    /// Issue #163's shape from the real fixture files: a VENDOR copy of A.vi and of its caller
    /// B.vi in <c>Vendor\</c> under the project folder. Vendor\B.vi links its OWN A.vi
    /// (<c>PTH0 ['', 'A.vi']</c>) - the same file name as the item, another file.
    /// </summary>
    private static void AddVendorCopy(string root, string folder = "Vendor")
    {
        Directory.CreateDirectory(Path.Combine(root, folder));
        foreach (var name in new[] { "A.vi", "B.vi" })
            File.Copy(Path.Combine(root, name), Path.Combine(root, folder, name));
    }

    [Fact]
    public void AClassItemFindsTheCallerOfItsMemberAndNotTheMember()
    {
        var root = CopyRelinkFixture();
        try
        {
            var project = WriteProject(root, ["A.vi", "B.vi", "C.vi", "Cls\\Cls.lvclass"]);
            var scan = LibraryTools.OutsideCallers(project, [Path.Combine(root, "Cls", "Cls.lvclass")]);
            Assert.Equal([Path.Combine(root, "C.vi")], scan.InProject);
            Assert.Empty(scan.NotInProject);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// The Sprinkler build of 2026-12-17: the main VI was added in ONE call with the class it calls,
    /// was taken to relink itself as an item, and came out eBad under `ok: true`. C.vi beside
    /// Cls.lvclass is that shape, in either order.
    /// </summary>
    [Fact]
    public void AVIItemThatCallsAClassItemOfTheSameCallIsACallerToo()
    {
        var root = CopyRelinkFixture();
        try
        {
            string cls = Path.Combine(root, "Cls", "Cls.lvclass"), c = Path.Combine(root, "C.vi");
            string a = Path.Combine(root, "A.vi"), b = Path.Combine(root, "B.vi");
            Assert.Equal([c], LibraryTools.ItemCallersOfClasses([cls, c]));
            Assert.Equal([c], LibraryTools.ItemCallersOfClasses([b, c, a, cls]));
            // the outside scan still leaves every item out
            var project = WriteProject(root, ["A.vi", "B.vi", "C.vi", "Cls\\Cls.lvclass"]);
            Assert.Empty(LibraryTools.OutsideCallers(project, [cls, c]).InProject);

            // no class item, or nothing calling it: LabVIEW finds a plain VI by its path
            Assert.Empty(LibraryTools.ItemCallersOfClasses([a, b, c]));
            Assert.Empty(LibraryTools.ItemCallersOfClasses([cls, a, b]));
            // a member of the class itself relinks with it
            Assert.Empty(LibraryTools.ItemCallersOfClasses([cls, Path.Combine(root, "Cls", "Touch.vi")]));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// The ATM build of 2026-12-11: a class's caller the project did NOT list (a Caraya test VI)
    /// was left broken by LabVIEW's route, and `ok: true` hid it. The plain VI's unlisted caller
    /// is not named: LabVIEW relinked such callers on load in the same build.
    /// </summary>
    [Fact]
    public void AnUnlistedCallerOfAClassItemIsNamedAsLeftBroken()
    {
        var root = CopyRelinkFixture();
        try
        {
            var project = WriteProject(root, ["A.vi", "Cls\\Cls.lvclass"]);
            var items = new[] { Path.Combine(root, "Cls", "Cls.lvclass"), Path.Combine(root, "A.vi") };
            Assert.Equal([Path.Combine(root, "C.vi")], LibraryTools.ClassCallersLeftBroken(project, items));

            var answer = new System.Text.Json.Nodes.JsonObject { ["ok"] = true };
            LibraryTools.AddCallersLeftBroken(answer, LibraryTools.ClassCallersLeftBroken(project, items));
            Assert.Equal(Path.Combine(root, "C.vi"), answer["callersLeftBroken"]![0]!.GetValue<string>());
            Assert.True(answer["ok"]!.GetValue<bool>());
            Assert.Contains("BEFORE", answer["callersLeftBrokenNote"]!.GetValue<string>());

            // An ITEM of the same call is opened and saved by the route, listed or not (ATM run 36).
            Assert.Empty(LibraryTools.ClassCallersLeftBroken(project, [.. items, Path.Combine(root, "C.vi")]));
            // Listed, it is relinked by the route, and nothing is left broken.
            var listed = WriteProject(root, ["A.vi", "C.vi", "Cls\\Cls.lvclass"]);
            Assert.Empty(LibraryTools.ClassCallersLeftBroken(listed, items));
            // No class item: nothing to name, whatever the project lists.
            Assert.Empty(LibraryTools.ClassCallersLeftBroken(project, [Path.Combine(root, "A.vi")]));
            var clean = new System.Text.Json.Nodes.JsonObject();
            LibraryTools.AddCallersLeftBroken(clean, []);
            Assert.Null(clean["callersLeftBroken"]);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// ATM run 4, 2026-12-11: the add stopped with 56003 after the classes and the opened callers were
    /// never saved. A stop now names the callers it could not save at the top of the answer.
    /// </summary>
    [Fact]
    public void CallersAStoppedAddCouldNotSaveAreNamedAtTheTop()
    {
        var answer = new System.Text.Json.Nodes.JsonObject { ["ok"] = false };
        LibraryTools.AddCallersLeftUnrelinked(answer, [@"C:\p\Tests\Test Deposit.vi"]);
        Assert.Equal(@"C:\p\Tests\Test Deposit.vi", answer["callersLeftUnrelinked"]![0]!.GetValue<string>());
        Assert.Contains("stopped part-way", answer["callersLeftUnrelinkedNote"]!.GetValue<string>());
        Assert.False(answer["ok"]!.GetValue<bool>());

        var clean = new System.Text.Json.Nodes.JsonObject();
        LibraryTools.AddCallersLeftUnrelinked(clean, []);
        Assert.Null(clean["callersLeftUnrelinked"]);
    }

    [Fact]
    public void AVIItemFindsItsCallerOnly()
    {
        var root = CopyRelinkFixture();
        try
        {
            var project = WriteProject(root, ["A.vi", "B.vi", "C.vi", "Cls\\Cls.lvclass"]);
            Assert.Equal([Path.Combine(root, "B.vi")],
                LibraryTools.OutsideCallers(project, [Path.Combine(root, "A.vi")]).InProject);
            // The caller's own file name is linked by nothing.
            var none = LibraryTools.OutsideCallers(project, [Path.Combine(root, "B.vi")]);
            Assert.Empty(none.InProject);
            Assert.Empty(none.NotInProject);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ASameNamedVendorCopyIsNoCaller()
    {
        // Before 2026-11-28 the file-name match returned BOTH B.vis, and the add opened and saved
        // the vendor's - issue #163, about 2 000 vendor VIs rewritten in LabVIEW 2026.
        var root = CopyRelinkFixture();
        try
        {
            AddVendorCopy(root);
            var project = WriteProject(root, ["A.vi", "B.vi"], dependencies: ["Vendor\\A.vi", "Vendor\\B.vi"]);
            var scan = LibraryTools.OutsideCallers(project, [Path.Combine(root, "A.vi")]);
            Assert.Equal([Path.Combine(root, "B.vi")], scan.InProject);
            Assert.Empty(scan.NotInProject);
            Assert.Empty(scan.Protected);
            // and the vendor's B.vi does call its own A.vi by path - it is the vendor's caller
            var vendor = LibraryTools.OutsideCallers(project, [Path.Combine(root, "Vendor", "A.vi")]);
            Assert.Equal([Path.Combine(root, "Vendor", "B.vi")], vendor.NotInProject);
            Assert.Empty(vendor.InProject);   // under Dependencies: never the project's own
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ACallerTheProjectDoesNotListIsReportedAndNotOpened()
    {
        var root = CopyRelinkFixture();
        try
        {
            var project = WriteProject(root, ["A.vi"]);
            var scan = LibraryTools.OutsideCallers(project, [Path.Combine(root, "A.vi")]);
            Assert.Empty(scan.InProject);
            Assert.Equal([Path.Combine(root, "B.vi")], scan.NotInProject);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ACallerInAnAddOnFolderIsNeverOpenedEvenWhenListed()
    {
        var root = CopyRelinkFixture();
        try
        {
            AddVendorCopy(root, Path.Combine("LVAddons", "drv"));
            var project = WriteProject(root, ["LVAddons\\drv\\A.vi", "LVAddons\\drv\\B.vi"]);
            var scan = LibraryTools.OutsideCallers(project, [Path.Combine(root, "LVAddons", "drv", "A.vi")]);
            Assert.Empty(scan.InProject);
            Assert.Equal([Path.Combine(root, "LVAddons", "drv", "B.vi")], scan.Protected);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void AMemberOfAListedClassCountsAsListed()
    {
        // Only the CLASS is listed; its member Touch.vi is the project's through it.
        var root = CopyRelinkFixture();
        try
        {
            var project = WriteProject(root, ["C.vi", "Cls\\Cls.lvclass"]);
            Assert.Contains(Path.Combine(root, "Cls", "Touch.vi"), LabVIEWMcp.Infra.CallerScan.ProjectFiles(project));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ListCallersOnlyAnswersFromTheFilesWithoutLabVIEW()
    {
        // listCallersOnly answers from the files: no LabVIEW step runs
        var root = CopyRelinkFixture();
        try
        {
            AddVendorCopy(root);
            var project = WriteProject(root, ["A.vi", "B.vi"]);
            var library = Path.Combine(root, "L.lvlib");
            File.WriteAllText(library,
                "<?xml version='1.0' encoding='UTF-8'?>\n<Library LVVersion=\"26008000\"></Library>\n");
            var answer = (JsonObject)JsonNode.Parse(new LibraryTools()
                .AddToLibraryAsync(library, Items(Path.Combine(root, "A.vi")), projectPath: project,
                                   listCallersOnly: true)
                .GetAwaiter().GetResult())!;
            Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
            Assert.Equal([Path.Combine(root, "B.vi")],
                answer["callers"]!["found"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Null(answer["callers"]!["notInProject"]);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>The path record LabVIEW 2026 saved for a call to a VI on a share (2026-12-16): type 3.</summary>
    [Fact]
    public void ALinkToANetworkShareIsResolved()
    {
        var record = System.Text.Encoding.Latin1.GetBytes(
            "PTH0\0\0\09\0\u0003\0\u0005\u000e\\\\localhost\\C$\u0004Temp\u000cLinkProbeFar\u0003lib\u000fRemote Scale.vi");
        Assert.Equal(@"\\localhost\C$\Temp\LinkProbeFar\lib\Remote Scale.vi",
            LabVIEWMcp.Infra.ViFile.LinkPath(record, 0, @"C:\work\Caller.vi"));
    }

    [Fact]
    public void LinkedPathsResolveTheRealLinkRecords()
    {
        var root = CopyRelinkFixture();
        try
        {
            Assert.Contains(Path.Combine(root, "A.vi"), LabVIEWMcp.Infra.ViFile.LinkedPaths(Path.Combine(root, "B.vi")));
            var c = LabVIEWMcp.Infra.ViFile.LinkedPaths(Path.Combine(root, "C.vi"));
            Assert.Contains(Path.Combine(root, "Cls", "Touch.vi"), c);
            Assert.Contains(Path.Combine(root, "Cls", "Cls.lvclass"), c);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
