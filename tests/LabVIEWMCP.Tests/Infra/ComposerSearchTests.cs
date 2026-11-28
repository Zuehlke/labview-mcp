using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Issue #163 (2026-11-28): the composer resolves a Call by FILE near the caller, and a driver's
/// layout put callees out of reach - `src\drv\Public\Trigger\Analog Edge\` callers of
/// `src\drv\Private\_Write Double.vi`, LUnit methods in `tests\drv\` calling `drv.lvlib` in
/// `src\drv\`. `projectPath` / `searchDirs` on the generating tools hand the project's folders to
/// the composer. The layout is rebuilt here with a real VI as the callee; the composer tests skip
/// where the bundled interpreter is missing, as the other composer tests do.
/// </summary>
public sealed class ComposerSearchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("composer-search-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string Dir(params string[] parts)
    {
        var d = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>The issue's layout: a project at the root, the callee and its library in src\drv.</summary>
    private string DriverLayout()
    {
        var callee = Res.FindRepoFile(Path.Combine("tests", "LabVIEWMCP.Tests", "Fixtures", "library-relink", "A.vi"));
        Assert.NotNull(callee);
        File.Copy(callee!, Path.Combine(Dir("src", "drv", "Private"), "_Write Double.vi"));
        File.WriteAllText(Path.Combine(Dir("src", "drv"), "drv.lvlib"), """
            <?xml version='1.0' encoding='UTF-8'?>
            <Library LVVersion="26008000">
            	<Item Name="Private" Type="Folder">
            		<Item Name="_Write Double.vi" Type="VI" URL="../Private/_Write Double.vi"/>
            	</Item>
            </Library>
            """);
        var project = Path.Combine(_root, "Drv.lvproj");
        File.WriteAllText(project, """
            <?xml version='1.0' encoding='UTF-8'?>
            <Project Type="Project" LVVersion="26008000">
            	<Item Name="My Computer" Type="My Computer">
            		<Item Name="drv.lvlib" Type="Library" URL="../src/drv/drv.lvlib"/>
            		<Item Name="Dependencies" Type="Dependencies">
            			<Item Name="Vendor.vi" Type="VI" URL="../vendor/deep/er/Vendor.vi"/>
            		</Item>
            		<Item Name="Build Specifications" Type="Build"/>
            	</Item>
            </Project>
            """);
        return project;
    }

    [Fact]
    public void A_project_gives_the_folders_of_its_listed_files_and_not_its_dependencies()
    {
        var project = DriverLayout();
        Dir("vendor", "deep", "er");

        var (folders, problem) = ComposerSearch.Resolve(project, null);

        Assert.Null(problem);
        // the project folder covers src\drv (2 levels) and src\drv\Private (3): one walk does it
        Assert.Equal([_root], folders);
        Assert.Contains(Path.Combine(_root, "src", "drv", "Private"), ComposerSearch.ProjectFolders(project));
        Assert.DoesNotContain(Path.Combine(_root, "vendor", "deep", "er"), ComposerSearch.ProjectFolders(project));
    }

    [Fact]
    public void A_folder_deeper_than_the_walk_is_kept_beside_its_ancestor()
    {
        string[] dirs = [@"C:\p", @"C:\p\a\b\c", @"C:\p\a\b\c\d", @"C:\p\a\b\c\d\e\f\g", @"C:\q"];
        var kept = ComposerSearch.Collapse(dirs).ToList();
        Assert.Equal([@"C:\p", @"C:\q", @"C:\p\a\b\c\d"], kept);
        Assert.Contains(@"C:\p", kept);
        Assert.Contains(@"C:\q", kept);
        Assert.DoesNotContain(@"C:\p\a\b\c", kept);     // 3 below C:\p: reached
        Assert.Contains(@"C:\p\a\b\c\d", kept);         // 4 below: not reached
        Assert.DoesNotContain(@"C:\p\a\b\c\d\e\f\g", kept); // 3 below the kept d
    }

    [Fact]
    public void Bad_search_arguments_are_named()
    {
        Assert.Contains("not an absolute path", ComposerSearch.Resolve(null, "relative\\x").Problem);
        Assert.Contains("not an existing folder", ComposerSearch.Resolve(null, Path.Combine(_root, "missing")).Problem);
        Assert.Contains("not an existing .lvproj", ComposerSearch.Resolve(Path.Combine(_root, "x.lvproj"), null).Problem);
        var two = Dir("a") + ";" + Dir("b", "c", "d", "e", "f");
        Assert.Equal(2, ComposerSearch.Resolve(null, two).Folders.Length);
    }

    [Fact]
    public void Use_adds_to_what_a_tool_set_and_puts_it_back()
    {
        AixmlComposer.ExtraSearch.Value = [@"C:\subject"];
        try
        {
            using (ComposerSearch.Use([@"C:\project"]))
                Assert.Equal([@"C:\subject", @"C:\project"], AixmlComposer.ExtraSearch.Value);
            Assert.Equal([@"C:\subject"], AixmlComposer.ExtraSearch.Value);
            using (ComposerSearch.Use([])) Assert.Equal([@"C:\subject"], AixmlComposer.ExtraSearch.Value);
        }
        finally { AixmlComposer.ExtraSearch.Value = null; }
    }

    private static string OneCall(string name, string target) => $"""
        <VI _name="{name}.vi" description="One call to a callee out of reach.">
          <Call inputs="" outputs="" target="{target}" uid="4210" uid_parent="root"/>
        </VI>
        """;

    private async Task<AixmlComposer.Result> ComposeAsync(string callerDir, string name, string target)
    {
        var setup = AixmlComposer.Locate(out _)!;
        var xml = Path.Combine(callerDir, name + ".xml");
        await File.WriteAllTextAsync(xml, OneCall(name, target));
        return await AixmlComposer.ComposeAsync(setup, xml, Path.Combine(callerDir, name + ".vi"), [], 300, default);
    }

    /// <summary>The issue's first case, reproduced: refused without the project, composed with it.</summary>
    [Fact]
    public async Task A_bare_name_callee_four_folders_away_resolves_only_through_the_project()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var project = DriverLayout();
        var callers = Dir("src", "drv", "Public", "Trigger", "Analog Edge");

        var refused = await ComposeAsync(callers, "Configure Edge", "_Write Double.vi");
        Assert.False(refused.Written);
        Assert.Contains("neither near the caller nor in the installation", refused.Message);
        Assert.Contains("projectPath or searchDirs", refused.Message);   // the refusal names its scope

        using (ComposerSearch.Use(ComposerSearch.Resolve(project, null).Folders))
        {
            var composed = await ComposeAsync(callers, "Configure Edge 2", "_Write Double.vi");
            Assert.True(composed.Written, composed.Message);
        }
    }

    /// <summary>The issue's second case: a test method in tests\drv calling drv.lvlib in src\drv.</summary>
    [Fact]
    public async Task A_library_member_called_from_a_test_folder_resolves_through_the_project()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var project = DriverLayout();
        var tests = Dir("tests", "drv", "unit", "trigger");

        var refused = await ComposeAsync(tests, "Test Edge", "drv.lvlib:_Write Double.vi");
        Assert.False(refused.Written);
        Assert.Contains("no drv.lvlib in the installation or near the caller", refused.Message);

        using (ComposerSearch.Use(ComposerSearch.Resolve(null, Path.Combine(_root, "src")).Folders))
        {
            var bySearchDir = await ComposeAsync(tests, "Test Edge 2", "drv.lvlib:_Write Double.vi");
            Assert.True(bySearchDir.Written, bySearchDir.Message);
        }
        using (ComposerSearch.Use(ComposerSearch.Resolve(project, null).Folders))
        {
            var byProject = await ComposeAsync(tests, "Test Edge 3", "drv.lvlib:_Write Double.vi");
            Assert.True(byProject.Written, byProject.Message);
        }
    }
}
