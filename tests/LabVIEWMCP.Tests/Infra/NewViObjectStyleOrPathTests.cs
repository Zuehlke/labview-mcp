using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Issue #203: "New VI Object is broken unless `path` is wired". Measured 2026-12-11 on LabVIEW
/// 2026 with the issue's own probe: broken with `style` and `path` both unwired; executable with
/// a U32 constant on `style`, and executable with an empty path on `path`. Clearing the donor's
/// wired flags and typing the unwired `style` U32 left it broken, so the node needs ONE of the two
/// wired - as each of the 19 New VI Object calls in NI's VI Scripting examples has it. The check
/// refuses the document before it is composed.
/// </summary>
public sealed class NewViObjectStyleOrPathTests
{
    /// <summary>The issue's probe (variant A), verbatim.</summary>
    private const string Neither = """
        <VI _name="newvi_A.vi" description="Probe: New VI Object, path unwired.">
          <Control _name="vi path" conIdx="0" connection="required" outputs="value:5001.value" type="string" uid="5001" uid_parent="root" value=""/>
          <Node _name="String To Path" inputs="string:5001.value" outputs="path:5010.path" uid="5010" uid_parent="root"/>
          <Node _name="Open VI Reference" inputs="vi path:5010.path" outputs="vi reference:5011.vi,error out:5011.err" uid="5011" uid_parent="root"/>
          <Node _name="Property Node" fields="read+Block Diagram" inputs="reference:5011.vi,error in (no error):5011.err" outputs="Block Diagram:5201.p0,reference out:,error out:5201.err" type="{LV.VI}" uid="5201" uid_parent="root"/>
          <Node _name="Property Node" fields="read+Position" inputs="reference:5201.p0,error in (no error):5201.err" outputs="Position:5202.p0,reference out:,error out:5202.err" type="{LV.GObject}" uid="5202" uid_parent="root"/>
          <Node _name="Subtract" inputs="x:5202.p0,y:5202.p0" outputs="x-y:5203.p" uid="5203" uid_parent="root"/>
          <Constant _name="object class" outputs="value:5204.value" type="ref{LV.Function}" uid="5204" uid_parent="root" value=""/>
          <Node _name="New VI Object" inputs="owner refnum:5201.p0,style:,position/next to:5203.p,error in (no error):5202.err,vi object class:5204.value,auto wire? (F):,path:,bounds:" outputs="object refnum:5205.obj,error out:5205.err" uid="5205" uid_parent="root"/>
          <Indicator _name="error out" conIdx="15" connection="recommended" inputs="value:5205.err" type="cluster{bool.status,int32.code,string.source}" uid="5190" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    /// <summary>Variant C of the issue: `path` and `style` left out of `inputs` entirely.</summary>
    private static string LeftOut => Neither.Replace(",auto wire? (F):,path:,bounds:", ",auto wire? (F):,bounds:")
                                            .Replace("owner refnum:5201.p0,style:,", "owner refnum:5201.p0,");

    /// <summary>The probe with a U32 constant on `style` - measured executable.</summary>
    private static string StyleWired => Neither
        .Replace("owner refnum:5201.p0,style:,", "owner refnum:5201.p0,style:5303.value,")
        .Replace("<Constant _name=\"object class\"",
                 "<Constant _name=\"style\" outputs=\"value:5303.value\" type=\"uint32\" uid=\"5303\" uid_parent=\"root\" value=\"0\"/>\n  <Constant _name=\"object class\"");

    /// <summary>The issue's variant B: an empty path on `path` - measured executable.</summary>
    private static string PathWired => Neither
        .Replace(",path:,bounds:", ",path:5302.path,bounds:")
        .Replace("<Constant _name=\"object class\"",
                 "<Constant _name=\"empty\" outputs=\"value:5301.value\" type=\"string\" uid=\"5301\" uid_parent=\"root\" value=\"\"/>\n" +
                 "  <Node _name=\"String To Path\" inputs=\"string:5301.value\" outputs=\"path:5302.path\" uid=\"5302\" uid_parent=\"root\"/>\n" +
                 "  <Constant _name=\"object class\"");

    [Fact]
    public void NeitherStyleNorPathWiredIsAnError()
    {
        var f = Assert.Single(AixmlCheck.Check(Neither), x => x.Code == AixmlCheck.NewViObjectWithoutStyleOrPath);
        Assert.Equal(AixmlCheck.Severity.Error, f.Severity);
        Assert.Equal("5205", f.Uid);
        Assert.Contains("`style`", f.Message);
        Assert.Contains("`path`", f.Message);
    }

    [Fact]
    public void BothLeftOutOfInputsIsTheSameError() =>
        Assert.Single(AixmlCheck.Check(LeftOut), x => x.Code == AixmlCheck.NewViObjectWithoutStyleOrPath);

    [Fact]
    public void StyleWiredIsClean() =>
        Assert.DoesNotContain(AixmlCheck.Check(StyleWired), x => x.Code == AixmlCheck.NewViObjectWithoutStyleOrPath);

    [Fact]
    public void PathWiredIsClean() =>
        Assert.DoesNotContain(AixmlCheck.Check(PathWired), x => x.Code == AixmlCheck.NewViObjectWithoutStyleOrPath);
}
