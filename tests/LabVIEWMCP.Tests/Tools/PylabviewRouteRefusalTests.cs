using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Refusals the pylabview route makes BEFORE the reader, the composer or LabVIEW is asked: a bad
/// argument is named, and the stand-in counts prove nothing was read, composed or run. They were
/// tests of NI's route until its removal (2026-12-21, docs/grpc-removal-plan.md); the rules are the
/// server's own and run on this route too.
/// </summary>
public sealed class PylabviewRouteRefusalTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-route-refusals");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    private void NothingReachedLabVIEW()
    {
        Assert.Equal(0, _lv.Reads);
        Assert.Equal(0, _lv.Composes);
        Assert.Equal(0, _lv.Runs);
    }

    [Fact]
    public async Task A_run_through_a_missing_llb_is_refused()
    {
        var answer = await new RunTools(PyLabviewStandIn.NoService()).RunViAndReadValuesAsync(
            Path.Combine(_dir.PathOf("Missing.llb"), "Member.vi"));

        Assert.Equal("viNotFound", Res.Str(answer, "errorKind"));
        NothingReachedLabVIEW();
    }

    [Fact]
    public async Task Malformed_inputs_json_fails_before_the_vi_is_touched()
    {
        var vi = _dir.Write("Add.vi", "not really a VI");

        var result = await new ActionTools(PyLabviewStandIn.NoService()).RunViAsTopLevelAsync(vi, "{not json");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        Assert.Contains("inputsJson", Res.Str(result, "error"));
        NothingReachedLabVIEW();
    }

    [Fact]
    public async Task Opening_with_no_arguments_at_all_is_refused_before_labview()
    {
        var result = await new ActionTools(PyLabviewStandIn.NoService()).OpenFileAsync();

        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        Assert.Contains("nothing to open", Res.Str(result, "error"));
        NothingReachedLabVIEW();
    }

    /// <summary>
    /// A .lvproj in viPath: this route checked projectPath alone until 2026-12-21, so the project
    /// was refused as a missing VI - or, when it existed, opened as one.
    /// </summary>
    [Fact]
    public async Task A_project_passed_as_a_vi_is_refused_with_the_right_parameter_named()
    {
        var project = _dir.Write("Fahrzeuge.lvproj", "<Project/>");

        var result = await new ActionTools(PyLabviewStandIn.NoService()).OpenFileAsync(project);

        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        Assert.Contains("projectPath", Res.Str(result, "error"));
        NothingReachedLabVIEW();
    }

    [Fact]
    public async Task A_vi_passed_as_a_project_is_refused_the_same_way()
    {
        var result = await new ActionTools(PyLabviewStandIn.NoService())
            .OpenFileAsync(projectPath: _dir.Write("My.vi", "not really a VI"));

        Assert.Equal("badArguments", Res.Str(result, "errorKind"));
        Assert.Contains("viPath", Res.Str(result, "error"));
        NothingReachedLabVIEW();
    }

    /// <summary>A property name with its category dropped kills LabVIEW in a conversion (CLAUDE.md).</summary>
    private const string Crashing = """
        <VI _name="ppn.vi" description="Probe">
          <Node _name="Open Application Reference" outputs="application reference:4200.application reference,error out:4200.error out" uid="4200" uid_parent="root"/>
          <Node _name="Property Node" fields="read+Version Number" inputs="reference:4200.application reference,error in (no error):4200.error out" outputs="Version Number:4210.Version Number,reference out:4210.reference out,error out:4210.error out" type="{LV.Application}" uid="4210" uid_parent="root"/>
          <Indicator _name="version" inputs="value:4210.Version Number" type="string" uid="4215" uid_parent="root" value=""/>
        </VI>
        """;

    [Fact]
    public async Task Convert_refuses_the_crashing_document_before_composing()
    {
        var xml = _dir.Write("crash.xml", Crashing);

        var result = await new AixmlTools(PyLabviewStandIn.NoService())
            .ConvertAixmlToViAsync(xml, _dir.PathOf("crash.vi"));

        Assert.Equal("propertyNameWouldCrashLabview", Res.Str(result, "errorKind"));
        NothingReachedLabVIEW();
    }

    [Fact]
    public async Task Validate_refuses_it_too_and_the_override_composes_it()
    {
        var xml = _dir.Write("crash.xml", Crashing);
        var tools = new AixmlTools(PyLabviewStandIn.NoService());

        var refused = await tools.ValidateAixmlAsync(xml);
        Assert.Equal("propertyNameWouldCrashLabview", Res.Str(refused, "errorKind"));
        NothingReachedLabVIEW();

        await tools.ValidateAixmlAsync(xml, allowUnknownPropertyNames: true);
        Assert.Equal(1, _lv.Composes);
    }
}
