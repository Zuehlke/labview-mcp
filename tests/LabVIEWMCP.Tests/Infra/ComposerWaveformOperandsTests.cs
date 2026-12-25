using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Operands LabVIEW does not take together composed a VI it called broken: a waveform and a number on the
/// arithmetic with error terminals once the error is wired, an array of waveforms compared with a number
/// (2026-12-25). Every line here is LabVIEW's own execution state. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerWaveformOperandsTests
{
    private const string Wave = "doublewaveform", Waves = "array{doublewaveform}", Number = "double", Numbers = "array{double}";
    private const string Error = "cluster{bool.status,int32.code,string.source}";

    private static async Task<(int Code, string Message)> ComposeAsync(string node, string x, string y, string more = "")
    {
        var setup = AixmlComposer.Locate(out _)!;
        using var tree = new TempTree("lvmcp-operands-");
        var xml = tree.PathOf("p.xml");
        static string Control(int uid, string name, string type) =>
            $"<Control uid=\"{uid}\" _name=\"{name}\" type=\"{type}\" value=\"{(type == Number ? "3" : "")}\" outputs=\"value:{uid}.v\"/>";
        await File.WriteAllTextAsync(xml, "<VI name=\"p.vi\" description=\"d\">" + Control(4201, "X", x) + Control(4202, "Y", y) + more + node + "</VI>");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"), [xml, tree.PathOf("p.vi")], 300, default);
        return (run.ExitCode, run.StdErr);
    }

    private static async Task Check(bool runs, string wanted, (int Code, string Message) made)
    {
        if (runs) Assert.True(made.Code == 0, made.Message);
        else
        {
            Assert.NotEqual(0, made.Code);
            Assert.Contains(wanted, made.Message);
        }
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("Multiply", "x*y", Wave, Number, "in", false)]
    [InlineData("Add", "x+y", Number, Wave, "out", false)]
    [InlineData("Divide", "x/y", Waves, Numbers, "in", false)]
    [InlineData("Subtract", "x-y", Number, Number, "in", false)]
    [InlineData("Multiply", "x*y", Wave, Number, "", true)]
    [InlineData("Multiply", "x*y", Wave, Number, "unread", true)]
    [InlineData("Add", "x+y", Wave, Wave, "in", true)]
    [InlineData("Subtract", "x-y", Waves, Wave, "out", true)]
    public async Task A_wired_error_takes_waveforms_only(string name, string result, string x, string y, string error, bool runs)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var into = error == "in" ? ",error in (no error):4203.v" : "";
        var from = error is "out" or "unread" ? ",error out:4210.e" : "";
        var more = error == "in" ? $"<Control uid=\"4203\" _name=\"error in\" type=\"{Error}\" value=\"[false,0,]\" outputs=\"value:4203.v\"/>"
            : error == "out" ? $"<Indicator uid=\"4204\" _name=\"error out\" type=\"{Error}\" value=\"[false,0,]\" inputs=\"value:4210.e\"/>" : "";
        await Check(runs, "only when BOTH operands are waveforms", await ComposeAsync(
            $"<Node uid=\"4210\" _name=\"{name} with Error Terminals\" inputs=\"x:4201.v,y:4202.v{into}\" outputs=\"{result}:4210.r{from}\"/>", x, y, more));
    }

    [Theory]
    [InlineData("Equal?", "x = y?", Waves, Number, false, "array of waveforms with a single number")]
    [InlineData("Greater?", "x &gt; y?", Number, Waves, false, "array of waveforms with a single number")]
    [InlineData("Equal?", "x = y?", Waves, Numbers, false, "")]
    [InlineData("Equal?", "x = y?", Waves, Wave, false, "")]
    [InlineData("Less?", "x &lt; y?", Wave, Number, false, "")]
    [InlineData("Equal?", "x = y?", Numbers, Number, true, "an array with a single value")]
    [InlineData("Equal?", "x = y?", Waves, Numbers, true, "waveforms with numbers")]
    [InlineData("Equal?", "x = y?", Waves, Waves, true, "")]
    [InlineData("Equal?", "x = y?", Wave, Number, true, "")]
    [InlineData("Equal?", "x = y?", Numbers, Number, false, "")]
    public async Task A_comparison_takes_the_pairs_LabVIEW_takes(string name, string result, string x, string y, bool aggregate, string refused)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await Check(refused == "", refused, await ComposeAsync(
            $"<Node uid=\"4210\" _name=\"{name}\"{(aggregate ? " aggregate=\"true\"" : "")} inputs=\"x:4201.v,y:4202.v\" outputs=\"{result}:4210.r\"/>", x, y));
    }
}
