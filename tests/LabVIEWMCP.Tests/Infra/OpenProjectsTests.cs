// =============================================================================
// OpenProjectsTests.cs - the open projects read from window titles and LabVIEW.ini,
// and the same-named library that made AddItem answer 56003 (2026-12-11).
// =============================================================================
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// THE FIXTURE is the measured situation of the ATM P/C OO run 2 (docs/cold-build-atm-pc-oo-2.md
/// §3.1): run 1's `ATM PC OO.lvproj` open and unsaved, holding its `ATM.lvlib`, while run 2 built
/// `ATM.lvlib` in another folder. Titles and the INI line are as LabVIEW wrote them.
/// </summary>
public sealed class OpenProjectsTests : IDisposable
{
    private readonly TempTree _tree = new("openprojects");

    public void Dispose() => _tree.Dispose();

    private (string Run1, string Run2) TwoBuilds()
    {
        var run1 = _tree.PathOf("run1");
        var run2 = _tree.PathOf("run2");
        Directory.CreateDirectory(run1);
        Directory.CreateDirectory(run2);
        var project = """
            <?xml version='1.0' encoding='UTF-8'?>
            <Project Type="Project" LVVersion="26008000">
            	<Item Name="My Computer" Type="My Computer">
            		<Item Name="ATM.lvlib" Type="Library" URL="../ATM.lvlib"/>
            	</Item>
            </Project>
            """;
        File.WriteAllText(Path.Combine(run1, "ATM PC OO.lvproj"), project);
        File.WriteAllText(Path.Combine(run2, "ATM PC OO 2.lvproj"), project);
        return (Path.Combine(run1, "ATM PC OO.lvproj"), Path.Combine(run2, "ATM PC OO 2.lvproj"));
    }

    [Fact]
    public void Project_explorer_titles_name_the_projects_and_the_unsaved_mark()
    {
        var found = OpenProjects.FromTitles(
            ["ATM PC OO.lvproj * - Project Explorer", "Context Help", "LabVIEW", "Other.lvproj - Project Explorer",
             "Main.vi Front Panel"]);

        Assert.Equal([("ATM PC OO.lvproj", true), ("Other.lvproj", false)], found);
    }

    [Fact]
    public void The_recent_project_list_is_read_from_the_ini_line()
    {
        var recent = OpenProjects.RecentProjects(
            ["RecentFiles.pathList=\"C:\\a\\x.vi\"",
             "RecentFiles.projectPathList=\"C:\\Temp\\ATM_11_12_2026\\ATM PC OO.lvproj;C:\\Temp\\B\\B.lvproj\""]);

        Assert.Equal([@"C:\Temp\ATM_11_12_2026\ATM PC OO.lvproj", @"C:\Temp\B\B.lvproj"], recent);
    }

    [Fact]
    public void Another_open_project_with_a_same_named_library_is_a_conflict()
    {
        var (run1, run2) = TwoBuilds();
        var others = OpenProjects.Others(
            ["ATM PC OO.lvproj * - Project Explorer", "ATM PC OO 2.lvproj - Project Explorer"],
            [run1, run2], run2);

        var other = Assert.Single(others);
        Assert.Equal(run1, other.Path);
        Assert.True(other.Unsaved);

        var conflict = Assert.Single(OpenProjects.SameNamedLibrary(others, Path.Combine(Path.GetDirectoryName(run2)!, "ATM.lvlib")));
        Assert.Equal(Path.Combine(Path.GetDirectoryName(run1)!, "ATM.lvlib"), conflict.LibraryPath);
    }

    [Fact]
    public void The_target_project_alone_and_another_library_name_are_no_conflict()
    {
        var (run1, run2) = TwoBuilds();

        Assert.Empty(OpenProjects.Others(["ATM PC OO 2.lvproj - Project Explorer"], [run1, run2], run2));

        var others = OpenProjects.Others(["ATM PC OO.lvproj - Project Explorer"], [run1], run2);
        Assert.Empty(OpenProjects.SameNamedLibrary(others, Path.Combine(Path.GetDirectoryName(run2)!, "Bank.lvlib")));
    }

    [Fact]
    public void An_open_project_the_recent_list_does_not_resolve_is_named_without_a_path()
    {
        var (_, run2) = TwoBuilds();

        var other = Assert.Single(OpenProjects.Others(["Elsewhere.lvproj - Project Explorer"], [], run2));

        Assert.Null(other.Path);
        Assert.Empty(OpenProjects.SameNamedLibrary([other], Path.Combine(Path.GetDirectoryName(run2)!, "ATM.lvlib")));
    }
}
