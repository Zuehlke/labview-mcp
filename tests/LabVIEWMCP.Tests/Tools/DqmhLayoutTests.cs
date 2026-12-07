using System.Text.RegularExpressions;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The choice between the classic DQMH scripting layout (5.x, 6.x) and DQMH 7.x, and the shape of
/// the 7.x wrapper documents - the parts that need no LabVIEW. The wrappers themselves were
/// composed, run and checked against DQMH 7.1.2.1547 on 2026-10-30 (docs/dqmh-scripting.md
/// section 10).
/// </summary>
public class DqmhLayoutTests
{
    private static readonly string Scripts = RepoTree.Path("scripts");

    public static TheoryData<string> Dqmh7WrapperNames()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(RepoTree.Path("scripts"), "lvdqmh_*_dqmh7.xml"))
            data.Add(Path.GetFileName(file));
        return data;
    }

    [Theory]
    [InlineData(@"project\Delacor\DQMH\_DQMH New Event\Parse Project for DQMH Modules.vi",
                DqmhLayout.Support + "Parse Project for DQMH Modules.vi")]
    [InlineData(@"project\Delacor\DQMH\_DQMH Remove Event\Get All Events in Module.vi",
                DqmhLayout.Support + "Get All Events in Module.vi")]
    [InlineData(@"project\Delacor\DQMH\_DQMH New Event\Find RT Tester on Disk.vi",
                DqmhLayout.Support + "Find RT Tester on Disk.vi")]
    [InlineData(@"project\Delacor\DQMH\_DQMH New Unit Test\Get All Events in Module.vi",
                @"project\Delacor\DQMH\_DQMH New Unit Test\Get All Events in Module (Unit Test).vi")]
    [InlineData(@"project\Delacor\DQMH\_DQMH New Event\Script New Event.vi",
                @"project\Delacor\DQMH\_DQMH New Event\Script New Event.vi")]
    [InlineData(@"project\Delacor\DQMH\_DQMH Rename Event\Rename Event.vi",
                @"project\Delacor\DQMH\_DQMH Rename Event\Rename Event.vi")]
    public void A_classic_target_is_relocated_to_where_7x_keeps_it(string classic, string v7) =>
        Assert.Equal(v7, DqmhLayout.Relocate(classic));

    [Fact]
    public void A_wrapper_with_a_7x_twin_is_chosen_only_for_7x()
    {
        Assert.Equal("lvdqmh_script_new_event_dqmh7",
            DqmhLayout.HelperFor(Scripts, "lvdqmh_script_new_event", DqmhGeneration.V7));
        Assert.Equal("lvdqmh_script_new_event",
            DqmhLayout.HelperFor(Scripts, "lvdqmh_script_new_event", DqmhGeneration.Classic));
        // a wrapper that calls no Delacor VI has one version for both
        Assert.Equal("lvdqmh_dirty_members",
            DqmhLayout.HelperFor(Scripts, "lvdqmh_dirty_members", DqmhGeneration.V7));
    }

    // ---------------------------------------------------------------- issue #178: one installation

    private const string ClassicInstall = "LabVIEW 2015";
    private const string ActiveInstall = "LabVIEW 2026";

    /// <summary>
    /// The station of issue #178, unwrapped into files: LabVIEW 2015 with a COMPLETE classic DQMH
    /// and LabVIEW 2026 with DQMH 7.x, its new-module targets all there or the last one missing.
    /// </summary>
    private static TempTree TwoInstallations(bool v7Complete)
    {
        var tree = new TempTree("dqmh-install");
        tree.Write(Path.Combine(ClassicInstall,
            @"project\Delacor\DQMH\_DQMH New Event\Parse Project for DQMH Modules.vi"), "");
        foreach (var target in DqmhNewModuleTools.Targets) tree.Write(Path.Combine(ClassicInstall, target), "");
        tree.Write(Path.Combine(ActiveInstall, DqmhLayout.V7Marker), "");
        var v7 = DqmhNewModuleTools.Targets.Select(DqmhLayout.Relocate).ToArray();
        foreach (var target in v7Complete ? v7 : v7.SkipLast(1)) tree.Write(Path.Combine(ActiveInstall, target), "");
        return tree;
    }

    [Fact]
    public void New_module_resolves_7x_in_the_LabVIEW_in_use_with_classic_DQMH_installed_beside_it()
    {
        using var tree = TwoInstallations(v7Complete: true);
        using var _ = DqmhLayout.UseInstallRoot(tree.PathOf(ActiveInstall));

        var route = DqmhLayout.Resolve(Scripts, "lvdqmh_new_module", DqmhNewModuleTools.Targets);

        Assert.NotNull(route);
        Assert.Equal(DqmhGeneration.V7, route.Generation);
        Assert.Equal("lvdqmh_new_module_dqmh7", route.Helper);
        Assert.All(route.Targets, t => Assert.StartsWith(tree.PathOf(ActiveInstall), t));
        Assert.Equal(DqmhGeneration.V7, DqmhLayout.Installed());
    }

    /// <summary>
    /// The bug itself: the LabVIEW in use lacks one target, another installation has them all. It
    /// took the other installation's classic scripter until 2026-12-07; now there is no route.
    /// </summary>
    [Fact]
    public void Another_installation_is_never_a_fallback()
    {
        using var tree = TwoInstallations(v7Complete: false);
        using var _ = DqmhLayout.UseInstallRoot(tree.PathOf(ActiveInstall));

        Assert.Null(DqmhLayout.Resolve(Scripts, "lvdqmh_new_module", DqmhNewModuleTools.Targets));
        Assert.Null(DqmhLayout.TargetPaths(DqmhNewModuleTools.Targets.Select(DqmhLayout.Relocate).ToArray()));
        // the classic installation alone would have answered
        Assert.Equal(DqmhGeneration.Classic, DqmhLayout.ResolveIn(tree.PathOf(ClassicInstall), Scripts,
            "lvdqmh_new_module", DqmhNewModuleTools.Targets)?.Generation);

        var message = DqmhLayout.MissingMessage("Script New Module.vi");
        Assert.Contains(tree.PathOf(ActiveInstall), message);
        Assert.Contains("DQMH 7.x", message);
    }

    [Fact]
    public void A_7x_only_tool_reports_classic_only_for_the_LabVIEW_in_use()
    {
        using var tree = TwoInstallations(v7Complete: true);
        string[] v7Only = [DqmhLayout.V7Marker];

        using (DqmhLayout.UseInstallRoot(tree.PathOf(ClassicInstall)))
        {
            Assert.Null(DqmhLayout.ResolveV7Only(Scripts, "lvdqmh_duplicate_event", v7Only, null, out var classic));
            Assert.True(classic);
        }
        using (DqmhLayout.UseInstallRoot(tree.PathOf(ActiveInstall)))
        {
            var route = DqmhLayout.ResolveV7Only(Scripts, "lvdqmh_duplicate_event", v7Only, null, out var classic);
            Assert.False(classic);
            Assert.Equal(DqmhGeneration.V7, route?.Generation);
        }
    }

    /// <summary>Every classic wrapper that reaches a moved VI has its twin - else 7.x would run it and fail.</summary>
    [Fact]
    public void Every_classic_wrapper_calling_a_moved_vi_has_a_7x_twin()
    {
        var moved = string.Join("|", DqmhLayout.MovedToSupport.Select(Regex.Escape));
        foreach (var file in Directory.EnumerateFiles(Scripts, "lvdqmh_*.xml")
                     .Where(f => !f.EndsWith(DqmhLayout.Suffix + ".xml")))
        {
            var text = File.ReadAllText(file);
            if (!Regex.IsMatch(text, "target=\"[^\"]*\\\\3A(" + moved + ")\"")) continue;
            var twin = file[..^4] + DqmhLayout.Suffix + ".xml";
            Assert.True(File.Exists(twin), $"{Path.GetFileName(file)} calls a VI DQMH 7.x moved, and has no twin");
        }
    }

    [Theory]
    [MemberData(nameof(Dqmh7WrapperNames))]
    public void A_7x_wrapper_calls_the_7x_layout_only(string name)
    {
        var text = File.ReadAllText(Path.Combine(Scripts, name));
        Assert.Contains($"_name=\"{name[..^4]}.vi\"", text);
        foreach (Match call in Regex.Matches(text, "<Call [^>]*>"))
        {
            var target = Regex.Match(call.Value, "target=\"([^\"]*)\"").Groups[1].Value;
            // the shared VIs live in the support library under 7.x, never in their old libraries
            foreach (var vi in DqmhLayout.MovedToSupport)
                if (target.EndsWith("\\3A" + vi))
                {
                    Assert.StartsWith("dqmh_lib_DQMH Scripting Support.lvlib", target);
                    Assert.DoesNotContain("error in (no error):", call.Value);
                }
            // our own sub-helpers are their 7.x twins too
            if (target.StartsWith("lvdqmh_"))
                Assert.EndsWith(DqmhLayout.Suffix + ".vi", target);
        }
    }

    /// <summary>
    /// Script New Event.vi takes ONE Event Info cluster in 7.x, and Request Consuming Loop must be
    /// the text Check EHL Scripting Type.vi compares against - `Event Handling Loop` - or Script
    /// Main VI.vi takes the helper-loop branch and fails with Error 1055 (issue #109).
    /// </summary>
    [Fact]
    public void The_7x_event_wrapper_bundles_event_info_for_the_event_handling_loop()
    {
        var text = File.ReadAllText(Path.Combine(Scripts, "lvdqmh_script_new_event_dqmh7.xml"));
        var call = Regex.Match(text, "<Call [^>]*Script New Event.vi\"[^>]*>").Value;
        Assert.Contains("Event Info:", call);
        Assert.DoesNotContain("Event Name:", call);
        Assert.Contains("[,,,0,,,0,0,,Event Handling Loop,0,false,]", text);
    }

    /// <summary>
    /// NI's ConvertAIXMLToVI wires a Bundle By Name's inputs by POSITION: the 7.x event wrapper
    /// named `input cluster` first and the fields out of order, and on grpc every input landed one
    /// field off - "a cluster of 0 elements", Error 1003 at Run VI (2026-10-30). The pylabview
    /// composer matches by name, so only the grpc build showed it. Inputs go in `fields` order with
    /// `input cluster` last, as NI's own exports write them.
    /// </summary>
    [Fact]
    public void Every_shipped_bundler_lists_its_inputs_in_field_order()
    {
        foreach (var file in Directory.EnumerateFiles(Scripts, "*.xml"))
            foreach (Match node in Regex.Matches(File.ReadAllText(file), "<Node _name=\"Bundle By Name\"[^>]*>"))
            {
                var fields = Regex.Match(node.Value, "fields=\"([^\"]*)\"").Groups[1].Value.Split(',');
                var inputs = Regex.Match(node.Value, "inputs=\"([^\"]*)\"").Groups[1].Value.Split(',')
                    .Select(i => i[..i.LastIndexOf(':')]).ToArray();
                Assert.True(inputs.SequenceEqual(fields.Append("input cluster")),
                    $"{Path.GetFileName(file)}: Bundle By Name inputs [{string.Join(", ", inputs)}] are not in field order");
            }
    }

    /// <summary>The three inputs Script New Module.vi gained in 7.x are wired (issue #109).</summary>
    [Fact]
    public void The_7x_module_wrapper_wires_the_new_required_inputs()
    {
        var call = Regex.Match(File.ReadAllText(Path.Combine(Scripts, "lvdqmh_new_module_dqmh7.xml")),
            "<Call [^>]*Script New Module.vi\"[^>]*>").Value;
        foreach (var input in new[] { "Module Description:", "Virtual Folder for Module Tester:",
                                      "Virtual Folder for Module Library:", "error in:" })
            Assert.Contains(input, call);
    }

    /// <summary>The classic wrappers are untouched - DQMH 5 and 6 keep running what they ran.</summary>
    [Fact]
    public void The_classic_event_wrapper_still_calls_the_classic_layout()
    {
        var text = File.ReadAllText(Path.Combine(Scripts, "lvdqmh_script_new_event.xml"));
        Assert.Contains("DQMH New Event.lvlib\\3AParse Project for DQMH Modules.vi", text);
        Assert.DoesNotContain("Scripting Support", text);
    }

    /// <summary>The duplicate dialog's list holds bare event names; matching ignores case and `.vi`.</summary>
    [Fact]
    public void A_duplicate_source_is_matched_by_bare_name()
    {
        string[] names = ["Set Target", "Read Status", "Temperature Changed"];
        Assert.Equal(1, DqmhDuplicateEventTools.EventIndex(names, "read status.vi"));
        Assert.Equal(-1, DqmhDuplicateEventTools.EventIndex(names, "Read"));
    }

    /// <summary>Delacor's ring strings, as the 7.1.2 duplicate dialog listed them.</summary>
    [Theory]
    [InlineData("Round Trip: Set Target.vi", 3)]
    [InlineData("Request and Wait for Reply: Read Status.vi", 2)]
    [InlineData("Broadcast: Temperature Changed.vi", 1)]
    [InlineData("Request: Set Rate.vi", 0)]
    public void A_ring_string_names_the_event_type(string ring, int type) =>
        Assert.Equal(type, DqmhDuplicateEventTools.TypeOf(ring));

    [Fact]
    public void Request_scoping_is_for_requests_and_a_consuming_loop_for_scoped_ones()
    {
        Assert.Null(DqmhTools.ScopingProblem(0, 1, "Acquisition Loop"));
        Assert.Null(DqmhTools.ScopingProblem(2, 2, "Event Handling Loop"));
        Assert.Null(DqmhTools.ScopingProblem(1, 0, "Event Handling Loop"));
        Assert.NotNull(DqmhTools.ScopingProblem(1, 1, "Event Handling Loop"));
        Assert.NotNull(DqmhTools.ScopingProblem(0, 0, "Acquisition Loop"));
    }

    /// <summary>Create Template Core.vi's three 7.x slots, read 2026-10-30.</summary>
    [Fact]
    public void The_7x_template_defaults_follow_delacor()
    {
        Assert.Equal(["Testers", "Modules", "Libraries"], DqmhTemplateTools.Dqmh7Defaults("", null, ""));
        Assert.Equal(["T", "M", "Code/Modules"], DqmhTemplateTools.Dqmh7Defaults("T", "M", @"Code\Modules"));
        Assert.Equal("Libraries", DqmhTemplateTools.Dqmh7Defaults("", "", @"C:\abs")[2]);
    }

    /// <summary>
    /// The DQMH7 demo build of 2026-10-30: a private request's loose call and a Round Trip's frame
    /// went unnamed because Main.vi was already broken. Each event names its own share now.
    /// </summary>
    [Fact]
    public void An_event_names_its_own_placeholders_when_main_was_already_broken()
    {
        var priv = DqmhHeadless.EventCompletion("Start Acquisition", 0, 1, "", "Heater",
            DqmhGeneration.V7, true, mainExecBefore: 0, mainExec: 0, testerExecBefore: 0, testerExec: 0);
        Assert.Contains(priv, i => i.Contains("Start Acquisition.vi loose") && i.Contains("Private.Start Acquisition"));
        Assert.Contains(priv, i => i.Contains("this event's own share"));
        Assert.Contains(priv, i => i.Contains("already NOT executable before this call;"));

        var roundTrip = DqmhHeadless.EventCompletion("Get Value", 3, 0, "Value Returned", "Heater",
            DqmhGeneration.V7, true, 0, 0, 0, 0);
        Assert.Contains(roundTrip, i => i.Contains("\"Get Value\" message frame") && i.Contains("Bundle By Name"));
        Assert.Contains(roundTrip, i => i.Contains("one for Value Returned, the Round Trip's broadcast half"));
    }

    [Fact]
    public void A_public_request_on_an_executable_module_needs_nothing()
    {
        Assert.Empty(DqmhHeadless.EventCompletion("Set Setpoint", 0, 0, "", "Heater",
            DqmhGeneration.V7, true, 1, 1, 1, 1));
        // the private-request loose call is a 7.x behaviour; classic gets the unmeasured note
        var classic = DqmhHeadless.EventCompletion("X", 0, 1, "", "M", DqmhGeneration.Classic, true, 1, 0, 1, 1);
        Assert.Single(classic);
        Assert.Contains("never been measured", classic[0]);
    }

    /// <summary>
    /// Issue #112: with no project path the file comparison had no folder, and every count read
    /// 0. It falls back to the module folder now.
    /// </summary>
    [Fact]
    public void The_snapshot_falls_back_to_the_module_folder()
    {
        var module = Directory.CreateTempSubdirectory("dqmh-snapshot").FullName;
        try
        {
            Assert.Equal(module, DqmhHeadless.SnapshotRoot(null, module));
            Assert.Equal(module, DqmhHeadless.SnapshotRoot(Path.Combine(module, "Missing", "x.lvproj"), module));
            Assert.Equal(module, DqmhHeadless.SnapshotRoot(Path.Combine(module, "p.lvproj"), null));
            Assert.Null(DqmhHeadless.SnapshotRoot(null, Path.Combine(module, "nope")));
        }
        finally
        {
            Directory.Delete(module, true);
        }
    }
}
