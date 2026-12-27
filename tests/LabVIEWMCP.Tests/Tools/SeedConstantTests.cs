using System.Xml.Linq;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The seed constant of a class or method test names its class on the class-constant route
/// (integration test of 2026-11-30): `seedClassPath` naming a CHILD was dropped in silence before,
/// because the composer took the class of the Call the constant feeds - the method's own class -
/// and a test of an override ran the parent's method (3 failures, no warning).
/// </summary>
public sealed class SeedConstantTests
{
    [Fact]
    public void A_class_seed_names_its_class_by_path()
    {
        var line = TestTools.SeedConstant(4300, classSeeds: true, @"C:\T\Fast Worker\Fast Worker.lvclass", "Seed1");
        var el = XElement.Parse(line.Trim());

        Assert.Equal("ref{UDClassInst}", (string?)el.Attribute("type"));
        Assert.Equal(@"C:\5CT\5CFast Worker\5CFast Worker.lvclass", (string?)el.Attribute("class"));
        Assert.Equal("Seed1", (string?)el.Attribute("_name"));
    }

    /// <summary>
    /// F7 of the same test: lvai_generate_test's three `Mode` constants fed a typedef terminal as
    /// the bare enum, all labelled alike, and a bind by label reached only the first. A constant
    /// for a typedef terminal now names its .ctl, which the generator binds.
    /// </summary>
    [Fact]
    public void A_case_constant_for_a_typedef_terminal_names_the_ctl()
    {
        var ctl = Path.Combine(Path.GetTempPath(), "Mode-" + Guid.NewGuid().ToString("n")[..8] + ".ctl");
        File.WriteAllText(ctl, "");
        try
        {
            var bound = XElement.Parse(TestTools.InputConstant(4300,
                new TestTools.Terminal("Mode", "uint16{Idle,Run,Done}", true, "required", ctl), "1").Trim());
            var plain = XElement.Parse(TestTools.InputConstant(4301,
                new TestTools.Terminal("Count", "int32", true, "required"), "3").Trim());

            Assert.Equal(ctl.Replace("\\", "\\5C"), (string?)bound.Attribute("ctl"));
            Assert.Equal("Mode", (string?)bound.Attribute("_name"));
            Assert.Null(plain.Attribute("ctl"));
        }
        finally { File.Delete(ctl); }
    }

    /// <summary>
    /// The live re-check of F7: three `Mode` constants with ctl= - the bind helper finds a constant
    /// by label and replaced one, two kept their dots. Two ctl= constants sharing a label are
    /// refused now, and the test generator labels them `Mode`, `Mode 2`, `Mode 3`.
    /// </summary>
    [Fact]
    public void Two_ctl_constants_sharing_a_label_are_refused()
    {
        var ctl = Path.Combine(Path.GetTempPath(), "Mode-" + Guid.NewGuid().ToString("n")[..8] + ".ctl");
        File.WriteAllText(ctl, "");
        try
        {
            var path = ctl.Replace("\\", "\\5C");
            var doc = $"""
                <VI _name="t.vi" description="x">
                  <Constant _name="Mode" ctl="{path}" type="uint16{"{"}A,B{"}"}" value="0" uid="4200" uid_parent="root" outputs="value:4200.value"/>
                  <Constant _name="Mode" ctl="{path}" type="uint16{"{"}A,B{"}"}" value="1" uid="4201" uid_parent="root" outputs="value:4201.value"/>
                </VI>
                """;
            var plan = LabVIEWMcp.Infra.ControlLook.Rewrite(doc, null, null);
            Assert.NotNull(plan.Refusal);
            Assert.Contains("share the label 'Mode'", plan.Refusal);

            var unique = LabVIEWMcp.Infra.ControlLook.Rewrite(doc.Replace("_name=\"Mode\" ctl=\"" + path + "\" type=\"uint16{A,B}\" value=\"1\"",
                                                                       "_name=\"Mode 2\" ctl=\"" + path + "\" type=\"uint16{A,B}\" value=\"1\""), null, null);
            Assert.Null(unique.Refusal);
            Assert.Equal(2, unique.Replacements.Count);
        }
        finally { File.Delete(ctl); }
    }

    /// <summary>
    /// ATM run 44 (2026-12-25): five VIs of a state machine refused at once, each naming one message
    /// typedef in several frames. Where the COMPOSER binds, a shared label is no reason to refuse; what
    /// it leaves is counted per constant, and LabVIEW's Replace is not let loose on an ambiguous label.
    /// </summary>
    [Fact]
    public async Task Constants_sharing_a_label_go_to_the_composer_and_never_to_Replace()
    {
        var ctl = Path.Combine(Path.GetTempPath(), "Mode-" + Guid.NewGuid().ToString("n")[..8] + ".ctl");
        File.WriteAllText(ctl, "");
        try
        {
            var path = ctl.Replace("\\", "\\5C");
            var doc = $"""
                <VI _name="t.vi" description="x">
                  <Constant _name="Mode" ctl="{path}" type="uint16{"{"}A,B{"}"}" value="0" uid="4200"/>
                  <Constant _name="Mode" ctl="{path}" type="uint16{"{"}A,B{"}"}" value="1" uid="4201"/>
                </VI>
                """;
            var plan = LabVIEWMcp.Infra.ControlLook.Rewrite(doc, null, null, keepTypedefCtl: true);

            Assert.Null(plan.Refusal);
            Assert.Equal(2, plan.Replacements.Count);
            Assert.All(plan.Replacements, r => Assert.True(r.SharedLabel));

            (bool, string, string) bound = (true, "Mode", ctl);
            Assert.Empty(LabVIEWMcp.Infra.ControlLook.LeftAfterBinding(plan.Replacements, [bound, bound]));
            // one bound, one not: the other is still there, and it is refused by name with no LabVIEW asked
            var left = LabVIEWMcp.Infra.ControlLook.LeftAfterBinding(plan.Replacements, [bound]);
            Assert.Single(left);
            var step = await LabVIEWMcp.Infra.ControlLook.RunAsync(@"C:\none.vi", left, 5, default);
            Assert.False(step["ok"]!.GetValue<bool>());
            Assert.Contains("a _name of its own", step["note"]!.GetValue<string>());
            Assert.Single(step["constantsSharingALabel"]!.AsArray());
        }
        finally { File.Delete(ctl); }
    }

    /// <summary>Loop re-test of 2026-11-30: ESC in a case value made the test document no XML.</summary>
    [Fact]
    public void A_control_character_in_a_value_is_written_as_an_AIXML_escape()
    {
        var line = TestTools.Constant(4300, "string", "a\u001bb\u0017c", "Text");
        var el = XElement.Parse(line.Trim());
        Assert.Equal(@"a\1Bb\17c", (string?)el.Attribute("value"));
        // the backslash rule still holds around it
        Assert.Equal(@"x\5Cy\1B", TestTools.EscapeValue("x\\y\u001b"));
    }

    /// <summary>Loop re-test of 2026-11-30: a case leaving a required input unwired wrote a broken VI.</summary>
    [Fact]
    public void A_case_leaving_a_required_input_unwired_is_refused_by_name()
    {
        var terminals = new[]
        {
            new TestTools.Terminal("Text", "string", true, "required"),
            new TestTools.Terminal("Number", "double", true, "recommended"),
            new TestTools.Terminal("error in", "cluster{bool.status,int32.code,string.source}", true, "required"),
        };
        var cases = new[]
        {
            new TestTools.Case("plus infinity", new() { ["Number"] = "inf" }, new() { ["Number out"] = "inf" }),
            new TestTools.Case("text given", new() { ["Text"] = "x" }, new() { ["Text out"] = "x" }),
        };

        var fault = TestTools.RequiredInputFault(cases, terminals);

        Assert.NotNull(fault);
        Assert.Contains("case 'plus infinity' leaves 'Text' unwired", fault);
        Assert.DoesNotContain("text given", fault);
        Assert.DoesNotContain("error in", fault);
    }

    [Fact]
    public void A_path_seed_carries_no_class()
    {
        var el = XElement.Parse(TestTools.SeedConstant(4300, classSeeds: false, @"C:\T\X.lvclass", "Seed1").Trim());

        Assert.Equal("path", (string?)el.Attribute("type"));
        Assert.Null(el.Attribute("class"));
    }
}
