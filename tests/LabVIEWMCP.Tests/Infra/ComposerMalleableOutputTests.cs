using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>The outputs of a malleable VI carry the types this caller gives them. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerMalleableOutputTests
{
    [Fact]
    public async Task A_malleable_VIs_output_has_the_type_this_caller_makes_of_it()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        // its file answers a variant, as JSONtext's From JSON Text.vim does
        var inner = tree.PathOf("inner.xml");
        await File.WriteAllTextAsync(inner, """
            <VI _name="Adapt.vi" description="Malleable.">
              <Control _name="like" type="variant" value="" uid="4201" uid_parent="root" conIdx="11" connection="recommended" outputs="value:4201.v"/>
              <Indicator _name="Data out" type="variant" value="" uid="4202" uid_parent="root" conIdx="3" connection="recommended" inputs="value:4201.v"/>
            </VI>
            """);
        var made = await new AixmlTools().ConvertAixmlToViAsync(inner, tree.PathOf("Adapt.vi"), checkExecutable: false);
        Assert.True(Res.Int(made, "errorCode") == 0, Res.Str(made, "errorMessage"));
        File.Move(tree.PathOf("Adapt.vi"), tree.PathOf("Adapt.vim"));
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Caller.">
              <Constant type="cluster{int32.size,string.by}" value="[1,x]" uid="4301" uid_parent="root" outputs="value:4301.v"/>
              <Call uid="4302" uid_parent="root" target="Adapt.vim" inputs="like:4301.v" outputs="Data out:4302.d"/>
              <Node _name="Unbundle By Name" uid="4303" uid_parent="root" fields="by" inputs="input cluster:4302.d" outputs="by:4303.by"/>
              <Indicator _name="by" type="string" value="" uid="4304" uid_parent="root" inputs="value:4303.by"/>
            </VI>
            <?lvmcp vimtypes uid="4302" types="Data out:cluster{int32.size,string.by}"?>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        await new AixmlTools().ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        Assert.Contains("<?lvmcp vimtypes uid=\"4302\" types=\"Data out:", await File.ReadAllTextAsync(tree.PathOf("back.xml")));
    }
}
