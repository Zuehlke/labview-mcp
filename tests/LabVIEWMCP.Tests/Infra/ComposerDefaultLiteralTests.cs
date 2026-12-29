using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The default of a control that its type cannot hold. A constant refused it, a control took its
/// type's default with exit 0 and one line in the report (2026-12-25, experiments/semantic-oracle
/// seed 168100): what the author wrote was lost. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerDefaultLiteralTests
{
    [Theory]
    [InlineData("Control", "array.2{string}", "[[],[x y]]", "ragged")]
    [InlineData("Control", "double", "abc", "could not convert")]
    [InlineData("Control", "cluster{double.a}", "[1,2]", "2 items for 1 fields")]
    [InlineData("Indicator", "bool", "yes", "a boolean is true or false")]
    public async Task A_default_its_type_cannot_hold_is_refused_by_name(string element, string type, string value, string why)
    {
        if (await ComposeAsync(element, type, value) is not { } composed) return;
        var message = Res.Str(composed, "errorMessage") + composed;
        Assert.False(Res.Int(composed, "errorCode") == 0, message);
        Assert.Contains("'Setting'", message);
        Assert.Contains(type, message);
        Assert.Contains(value, message);
        Assert.Contains(why, message);
    }

    [Theory]
    [InlineData("double", "")]
    [InlineData("cluster{double.a}", "0")]
    [InlineData("uint16{Off,On}", "On")]
    [InlineData("ref{Visa.Instr}", "COM1")]
    [InlineData("array.2{string}", "[[&quot;&quot;],[x y]]")]
    public async Task A_default_it_can_hold_still_composes(string type, string value)
    {
        if (await ComposeAsync("Control", type, value) is not { } composed) return;
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
    }

    private static async Task<string?> ComposeAsync(string element, string type, string value)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        using var tree = new TempTree("lvmcp-composer-");
        var net = element == "Control" ? "outputs" : "inputs";
        await File.WriteAllTextAsync(tree.PathOf("probe.xml"), $"""
            <VI _name="Probe.vi" description="Default probe.">
              <{element} _name="Setting" type="{type}" uid="4201" uid_parent="root" value="{value}" {net}="value:"/>
            </VI>
            """);
        return await new AixmlTools().ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
    }
}
