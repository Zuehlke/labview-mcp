using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The numeric primitives whose result the composer still took from their part's donor (2026-12-24,
/// experiments/semantic-oracle/ops_numerics.py): a comparison of clusters answered ONE Boolean, so
/// Cluster To Array behind it was refused; a conversion of a cluster kept the input's numbers; Split
/// Number answered bytes; time stamps, waveforms and complex numbers kept the donor's representation.
/// LabVIEW's answers were measured by running them. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerNumericResultTypeTests
{
    private const string Sources = """
          <Constant _name="I" type="int32" value="3" outputs="value:1.i" uid="4201" uid_parent="root"/>
          <Constant _name="W" type="uint16" value="3" outputs="value:1.w" uid="4202" uid_parent="root"/>
          <Constant _name="S" type="single" value="1" outputs="value:1.s" uid="4203" uid_parent="root"/>
          <Constant _name="D" type="double" value="1" outputs="value:1.d" uid="4204" uid_parent="root"/>
          <Constant _name="T" type="timestamp" value="3800000000" outputs="value:1.t" uid="4205" uid_parent="root"/>
          <Constant _name="C" type="cluster{int32.a,double.b}" value="[1,2]" outputs="value:1.c" uid="4206" uid_parent="root"/>
          <Constant _name="Z" type="complexsingle" value="1+1i" outputs="value:1.z" uid="4207" uid_parent="root"/>
          <Constant _name="Y" type="array{double}" value="[1,2]" outputs="value:1.y" uid="4208" uid_parent="root"/>
          <Node _name="Build Waveform" fields="Y" inputs="waveform:,Y:1.y" outputs="output waveform:1.f" uid="4209" uid_parent="root"/>
          <Constant _name="U" type="uint32" value="1" outputs="value:1.u" uid="4211" uid_parent="root"/>
          <Constant _name="X" type="array{string}" value="[1,2]" outputs="value:1.x" uid="4212" uid_parent="root"/>
          <Constant _name="Q" type="uint64" value="1" outputs="value:1.e" uid="4213" uid_parent="root"/>
          <Constant _name="F" type="string" value="%d" outputs="value:1.fmt" uid="4214" uid_parent="root"/>
          <Node _name="Obtain Queue" inputs="element data type:1.e" outputs="queue out:1.q" uid="4215" uid_parent="root"/>
        """;

    [Theory]
    [InlineData("Equal?", "x:1.c,y:1.c", "x = y?", "cluster{bool,bool}")]
    [InlineData("To Single Precision Float", "number:1.c", "single precision float", "cluster{single,single}")]
    [InlineData("Split Number", "x:1.i", "hi(x)", "uint16")]
    [InlineData("Join Numbers", "hi:1.w,lo:1.w", "(hi.lo)", "uint32")]
    [InlineData("Sine &amp; Cosine", "x:1.i", "sin(x)", "double")]
    [InlineData("To Time Stamp", "number:1.i", "Time Stamp", "timestamp")]
    [InlineData("Add", "x:1.t,y:1.d", "x+y", "timestamp")]
    [InlineData("Subtract", "x:1.t,y:1.t", "x-y", "double")]
    [InlineData("Multiply", "x:1.f,y:1.d", "x*y", "doublewaveform")]
    [InlineData("Add", "x:1.z,y:1.d", "x+y", "complexdouble")]
    [InlineData("Add", "x:1.z,y:1.i", "x+y", "complexsingle")]
    [InlineData("Re/Im To Complex", "x:1.s,y:1.i", "x + iy", "complexsingle")]
    [InlineData("Re/Im To Complex", "x:1.i,y:1.i", "x + iy", "complexdouble")]
    [InlineData("Complex To Polar", "r * e^(i*theta):1.z", "r", "single")]
    [InlineData("Absolute Value", "x:1.z", "abs(x)", "single")]
    [InlineData("Tangent", "x:1.i", "tan(x)", "double")]
    [InlineData("Tangent", "x:1.c", "tan(x)", "cluster{double,double}")]
    [InlineData("Power Of X", "y:1.i,x:1.i", "x^y", "double")]
    [InlineData("Round To Nearest", "number:1.d", "nearest integer value", "double")]
    [InlineData("Equal?", "x:1.t,y:1.t", "x = y?", "bool")]
    [InlineData("Greater?", "x:1.f,y:1.d", "x > y?", "array{bool}")]
    [InlineData("Number To Exponential String", "number:1.y,precision (6):1.i", "E-format string", "array{String}")]
    [InlineData("Number To Decimal String", "number:1.i", "decimal integer string", "String")]
    [InlineData("Decimal String To Number", "string:1.fmt,default (0L):1.u", "offset past number", "int32")]
    [InlineData("Decimal String To Number", "string:1.x,default (0L):1.u", "offset past number", "array{int32}")]
    [InlineData("Scan From String", "input string:1.fmt,format string:1.fmt,default value 1:1.u", "offset past scan", "int32")]
    [InlineData("Hexadecimal String To Number", "string:1.fmt,offset:1.i", "number", "uint32")]
    [InlineData("Decimal String To Number", "string:1.fmt,offset:1.i,default (0L):1.w", "number", "uint16")]
    [InlineData("Decimal String To Number", "string:1.x,offset:1.i,default (0L):1.w", "number", "array{uint16}")]
    [InlineData("Fract/Exp String To Number", "string:1.x,offset:1.i", "number", "array{double}")]
    [InlineData("Enqueue Element", "queue:1.q,element:1.i", "queue out", "queue{NumUInt64}")]
    public async Task A_result_carries_the_type_LabVIEW_gives_it(string node, string inputs, string output, string expected)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Numeric result type probe.">
            {Sources}
              <Node _name="{node}" inputs="{inputs}" outputs="{output}:2.r" uid="4210" uid_parent="root"/>
            </VI>
            """);
        // the composer's own type of the net, the question nettypes.py asks
        var script = tree.Write("nettype.py", """
            import sys
            sys.path.insert(0, sys.argv[1])
            import aixml2vi as A

            def shape(t):
                k = t.get("Type")
                if k in ("Array", "SubArray"): return "array{%s}" % shape(A.fields(t)[0])
                if k == "Cluster": return "cluster{%s}" % ",".join(shape(f) for f in A.fields(t))
                if k == "Refnum": return "%s{%s}" % (t.get("RefType").lower(), ",".join(shape(f) for f in A.fields(t)))
                if k == "TypeDef": return shape(A.fields(t)[0])
                if k == "MeasureData": return {"TimeStamp": "timestamp", "Float64Waveform": "doublewaveform"}.get(t.get("Flavor"), t.get("Flavor"))
                return {"NumFloat64": "double", "NumFloat32": "single", "Boolean": "bool", "NumUInt16": "uint16",
                        "NumUInt32": "uint32", "NumInt32": "int32", "NumUInt8": "uint8",
                        "NumComplex64": "complexsingle", "NumComplex128": "complexdouble"}.get(k, k)

            c = A.Composer(A.OWN_PARTS)
            c.compose(sys.argv[2])
            print(shape(c.net_type["2.r"]))
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, script, [setup.ComposerDirectory, xml], 120, default);

        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal(expected, run.StdOut.Trim().Split('\n')[^1].Trim());
    }
}
