using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Typedef CONSTANTS that share a label, or have none - the state constants of nearly every state
/// machine. An export left their ctl= out, because LabVIEW's helper finds a constant by its label; the
/// composer binds each by element, so 299 of them in 55 of NI's examples lost their typedef for nothing
/// (2026-12-25). The real example SKIPS without the bundled interpreter or the examples.
/// </summary>
public sealed class ComposerSharedLabelTypedefTests
{
    [Fact]
    public async Task A_constant_without_a_label_is_the_composers_and_never_LabVIEWs()
    {
        using var tree = new TempTree("lvmcp-sharedlabel-");
        var ctl = tree.PathOf("State.ctl");
        File.WriteAllText(ctl, "");
        var document = $"<VI _name=\"t.vi\" description=\"\"><Constant _name=\"\" ctl=\"{ctl.Replace("\\", "\\5C")}\" type=\"uint16\" value=\"0\" uid=\"4200\" outputs=\"value:\"/></VI>";
        var asked = ControlLook.Rewrite(document, null, null, keepTypedefCtl: true).Replacements;
        Assert.Empty(ControlLook.LeftAfterBinding(asked, [(true, "", ctl)]));
        // left by the composer: LabVIEW's Replace has no label to find it by, so it is refused by name
        var step = await ControlLook.RunAsync(@"C:\none.vi", ControlLook.LeftAfterBinding(asked, []), 5, default);
        Assert.False(step["ok"]!.GetValue<bool>());
        Assert.Contains("'State', 'State 2'", step["note"]!.GetValue<string>());
    }

    [Fact]
    public void Nothing_is_refused_before_the_composer_ran()
    {
        using var tree = new TempTree("lvmcp-sharedlabel-");
        var ctl = tree.PathOf("State.ctl");
        File.WriteAllText(ctl, "");
        var one = $"<Constant _name=\"State\" ctl=\"{ctl.Replace("\\", "\\5C")}\" type=\"uint16\" value=\"0\" uid=\"4200\" outputs=\"value:\"/>";
        var document = $"<VI _name=\"t.vi\" description=\"\">{one}{one.Replace("4200", "4201")}{one.Replace("4200", "4202").Replace("State\" ctl", "\" ctl")}</VI>";
        Assert.NotNull(ControlLook.Rewrite(document, null, null).Refusal);
        var plan = ControlLook.Rewrite(document, null, null, keepTypedefCtl: true);
        Assert.Null(plan.Refusal);
        Assert.Equal(3, plan.Replacements.Count);
        Assert.Equal(3, Regex.Matches(plan.Aixml, " ctl=").Count);
    }

    [Fact]
    public async Task Every_state_constant_of_an_example_keeps_its_typedef()
    {
        // 18 constants of Accept State.ctl, none with a label of its own
        if (AixmlComposer.Locate(out _) is not { } setup ||
            ShippingExamples.Find(@"Connectivity\Web Services\Weather Monitor\Web Service\Accept\Parse Accept Header.vi") is not { } vi) return;
        using var tree = new TempTree("lvmcp-sharedlabel-");
        var (xml, copy, back) = (tree.PathOf("a.xml"), tree.PathOf("Parse Accept Header.vi"), tree.PathOf("b.xml"));
        async Task<string> Run(string script, params string[] arguments)
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), arguments, 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            return File.ReadAllText(arguments[1]);
        }
        static int States(string text) => Regex.Matches(text, "<Constant [^>]*ctl=\"[^\"]*Accept State.ctl\"").Count;
        var first = States(await Run("vi2aixml.py", vi, xml));
        Assert.True(first > 15, $"{first} constants name the typedef");
        // by the FILE, not only by the reader: composed again where the original stands, every one is a holder
        var made = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, copy, "--search", Path.GetDirectoryName(vi)!], 300, default);
        Assert.True(made.ExitCode == 0, made.StdErr);
        Assert.Equal(first, States(await Run("vi2aixml.py", copy, back)));
    }
}
