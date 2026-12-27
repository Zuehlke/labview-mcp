using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// LabVIEW saves some inputs with terminal flag 0x4000 instead of 0x8000. An UNWIRED one was read as an output:
/// `error in` of a Destroy User Event in a DQMH module (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ReaderUnwiredInputTests
{
    [Fact]
    public async Task An_unwired_input_with_the_second_sink_flag_stays_an_input()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Destroy a user event.">
              <Control _name="Event" type="ref{UserEvent}{int32.Code}" value="" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Node _name="Destroy User Event" inputs="user event:4200.v,error in:" outputs="error out:" uid="4210" uid_parent="root"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var pylabview = new PyLabviewTools();
        var extracted = JsonNode.Parse(await pylabview.ExtractAsync(tree.PathOf("probe.vi"), tree.PathOf("x"), annotate: false, 120, default))!;
        var main = extracted["mainXml"]!.GetValue<string>();
        var heap = Directory.GetFiles(Path.GetDirectoryName(main)!, "*_BDHb.xml").Single();
        var text = await File.ReadAllTextAsync(heap);
        // the term of parmIndex 3, `error in`
        var term = new Regex(@"<objFlags>32768</objFlags>(\s*<dco class=""parm"" uid=""\d+"">(?:(?!</dco>).)*<parmIndex>3</parmIndex>)", RegexOptions.Singleline);
        Assert.Single(term.Matches(text));
        await File.WriteAllTextAsync(heap, term.Replace(text, "<objFlags>16384</objFlags>$1"));
        await pylabview.RebuildAsync(main, tree.PathOf("flagged.vi"));

        await tools.ConvertViToAixmlAsync(tree.PathOf("flagged.vi"), tree.PathOf("back.xml"));
        var back = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        Assert.Matches("inputs=\"user event:[^\"]*,error in:\"", back);
        Assert.Matches("outputs=\"error out:\"", back);
    }
}
