using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_run_vi_as_top_level runs through lvai_run_vi_and_read_values over ActiveX since NI's
/// service went (2026-12-21, docs/grpc-removal-plan.md); what is left here is what it refuses
/// before LabVIEW - the stand-in counts that no run reached it.
/// </summary>
public class ActionRunViTests
{
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    [Fact]
    public async Task Malformed_inputs_json_fails_before_the_vi_is_touched()
    {
        var result = await new ActionTools()
            .RunViAsTopLevelAsync(@"C:\p\Add.vi", "{not json");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        Assert.Contains("inputsJson", Res.Str(result, "error"));
        Assert.Equal(0, _lv.Runs);   // nothing was run
    }

    [Fact]
    public async Task A_json_array_of_inputs_is_rejected_before_running()
    {
        var result = await new ActionTools()
            .RunViAsTopLevelAsync(@"C:\p\Add.vi", """["3","4"]""");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal(0, _lv.Runs);
    }
}

/// <summary>
/// lvai_open_file's refusals before LabVIEW. The open itself goes over ActiveX since NI's service
/// went (2026-12-21, docs/grpc-removal-plan.md); the tests of what NI's OpenFile request carried
/// went with it. The stand-in counts that no helper run reached LabVIEW.
/// </summary>
public class ActionOpenFileTests
{
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    /// <summary>
    /// A .lvproj handed to viPath is refused HERE, before LabVIEW gets to answer it, because
    /// LabVIEW's answer is actively misleading: `Error 7, File not found` about a file that plainly
    /// exists on disk. Measured 2026-08-27 - three identical Error 7 answers cost a diagnosis that
    /// went to the disk, the XML and the URL resolution before reaching the argument name, while
    /// lvai_describe_project read the very same path with errorCode 0 the whole time.
    ///
    /// THE SECOND SENTENCE OF THIS COMMENT USED TO READ "there is no `filePath` parameter, and a
    /// near-miss name is folded onto the closest declared one - which is `viPath`", AND THAT IS
    /// FALSE. The fold normalises `_`, `-` and case only, so `vi_path` reaches `viPath` and
    /// `filePath` reaches nothing at all - it is DROPPED, and the call then names no file. That is
    /// a different fault with a different fix, now guarded separately (see OpenFilePrecheckTests),
    /// and believing the old sentence in 2026-09-14 sent a session hunting for a path that had been
    /// passed as a VI, which had not happened.
    /// </summary>
    [Fact]
    public async Task A_project_passed_as_a_vi_is_refused_with_the_right_parameter_named()
    {
        var result = await new ActionTools()
            .OpenFileAsync(@"C:\temp\demo\fahrzeuge\Fahrzeuge.lvproj");

        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        var message = Res.Str(result, "error");
        Assert.Contains("projectPath", message);
        Assert.Contains("projectName", message);
        // And nothing reached LabVIEW, so the misleading Error 7 is never produced.
        Assert.Equal(0, _lv.Runs);
    }

    [Fact]
    public async Task A_vi_passed_as_a_project_is_refused_the_same_way()
    {
        var result = await new ActionTools()
            .OpenFileAsync(projectPath: @"C:\p\My.vi");

        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        Assert.Contains("viPath", Res.Str(result, "error"));
        Assert.Equal(0, _lv.Runs);
    }

    /// <summary>
    /// THIS TEST ASSERTED THE OPPOSITE UNTIL 2026-09-14: that a call naming no file "still round
    /// trips" to LabVIEW. It does not any more, and the change is the fix rather than a regression.
    ///
    /// What that round trip actually produces is `Error 7, File not found` about a file nobody
    /// named - measured five times over three real paths in one session, alongside a refuted
    /// hypothesis about the foreground window and a LabVIEW kill and restart, before anyone
    /// suspected the call itself. The old assertion only ever checked that nulls marshal as empty
    /// strings; it was plumbing written down as a decision.
    /// </summary>
    [Fact]
    public async Task Calling_with_no_arguments_at_all_is_refused_before_labview()
    {
        var result = await new ActionTools().OpenFileAsync();

        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        Assert.Contains("nothing to open", Res.Str(result, "error"));
        Assert.Equal(0, _lv.Runs);
    }
}
