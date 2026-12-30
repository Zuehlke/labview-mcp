using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The texts an edit lost in silence (issue #325): the text ON a Boolean (<c>buttonText=</c>) and the name a call,
/// function or structure SHOWS on the diagram (<c>nodeLabel=</c>). Composed, read back, and changed in the original file.
/// </summary>
public sealed class ShownNamesTests
{
    private const string Probe = """
        <VI _name="Names.vi" description="Names.">
          <Control _name="stop" type="bool" look="OK Button (modern)" buttonText="Stop Server now" uid="4201" uid_parent="root" value="false" outputs="value:4201.v"/>
          <Control _name="usual" type="bool" look="Stop Button" uid="4202" uid_parent="root" value="false" outputs="value:4202.v"/>
          <Control _name="push" type="bool" buttonText="OFF,ON" uid="4203" uid_parent="root" value="true" outputs="value:"/>
          <Indicator _name="lamp" type="bool" buttonText="Türe\2C offen" uid="4204" uid_parent="root" value="false" inputs="value:4210.o"/>
          <Control _name="blank" type="bool" look="Cancel Button (modern)" buttonText="" uid="4205" uid_parent="root" value="false" outputs="value:"/>
          <Node _name="Or" nodeLabel="DQMH_ANY" uid="4210" uid_parent="root" inputs="x:4201.v,y:4202.v" outputs="x .or. y?:4210.o"/>
          <Structure _name="While Loop" nodeLabel="Main\3A loop" label="Runs once" uid="4220" uid_parent="root">
            <Constant type="bool" uid="4221" uid_parent="4220" value="true" outputs="value:4221.v"/>
            <Condition uid="4222" uid_parent="4220" inputs="value:4221.v"/>
          </Structure>
        </VI>
        """;

    private static Dictionary<string, string?> Texts(XElement vi) => vi.Descendants()
        .Where(e => e.Name.LocalName is "Control" or "Indicator" or "Node" or "Structure")
        .ToDictionary(e => (string)e.Attribute("_name")!, e => (string?)e.Attribute("buttonText") ?? (string?)e.Attribute("nodeLabel"));

    [Fact]
    public async Task Button_texts_and_shown_names_are_read_back_and_changed_in_the_original()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-names-");
        async Task Run(string script, params string[] args)
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), args, 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
        }
        string vi = tree.PathOf("Names.vi"), was = tree.PathOf("was.xml"), want = tree.PathOf("want.xml");
        await File.WriteAllTextAsync(tree.PathOf("p.xml"), Probe);
        await Run("aixml2vi.py", tree.PathOf("p.xml"), vi);
        await Run("vi2aixml.py", vi, was);

        var doc = XDocument.Load(was);
        var read = Texts(doc.Root!);
        Assert.Equal("Stop Server now", read["stop"]);
        Assert.Null(read["usual"]);                       // the STOP its palette object shows by itself is no news
        Assert.Equal("OFF,ON", read["push"]);
        Assert.Equal(@"Türe\2C offen", read["lamp"]);
        Assert.Equal("", read["blank"]);
        Assert.Equal("DQMH_ANY", read["Or"]);
        Assert.Equal(@"Main\3A loop", read["While Loop"]);

        XElement Named(string name) => doc.Root!.Descendants().First(e => (string?)e.Attribute("_name") == name);
        Named("stop").SetAttributeValue("buttonText", "Halt");
        Named("push").SetAttributeValue("buttonText", null);
        Named("While Loop").SetAttributeValue("nodeLabel", "Poll");
        Named("Or").SetAttributeValue("nodeLabel", null);
        await File.WriteAllTextAsync(want, doc.ToString());
        await Run("patch_edit.py", vi, was, want, tree.PathOf("Out.vi"));
        await Run("vi2aixml.py", tree.PathOf("Out.vi"), tree.PathOf("is.xml"));
        var after = Texts(XDocument.Load(tree.PathOf("is.xml")).Root!);
        Assert.Equal("Halt", after["stop"]);
        Assert.Null(after["push"]);
        Assert.Equal("Poll", after["While Loop"]);
        Assert.Null(after["Or"]);
        Assert.Equal(@"Türe\2C offen", after["lamp"]);
    }

    /// <summary>The composer, the lint and the check know the same visible items.</summary>
    [Fact]
    public void The_visible_items_are_the_composers()
    {
        string[] Quoted(string file, string from, string to)
        {
            var text = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", file)).ReplaceLineEndings("\n");
            var at = text.IndexOf(from, StringComparison.Ordinal) + from.Length;
            return Regex.Matches(text[at..text.IndexOf(to, at, StringComparison.Ordinal)], "\"([A-Z][A-Za-z ]+)\"").Select(m => m.Groups[1].Value)
                .Distinct().Order(StringComparer.Ordinal).ToArray();
        }
        var known = FrontPanelState.VisibleItems.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(known, Quoted(Path.Combine("aixml-pylabview", "panel_objects.py"), "\nVISIBLE_ITEMS = {", "\n}"));
        Assert.Equal(known, Quoted("aixml_lint.py", "\nVISIBLE_ITEMS = (", ")\n"));
    }

    [Fact]
    public void A_text_where_none_belongs_is_an_error_before_the_composer_refuses_it()
    {
        var codes = AixmlCheck.Check("""
            <VI _name="x.vi" description="d">
              <Control _name="n" type="double" buttonText="Go" uid="4201" uid_parent="root" value="0" outputs="value:"/>
              <Control _name="b" type="bool" buttonText="a,b,c" uid="4202" uid_parent="root" value="false" outputs="value:"/>
              <Control _name="c" type="bool" nodeLabel="Go" uid="4203" uid_parent="root" value="false" outputs="value:"/>
              <Node _name="Not" nodeLabel="" uid="4204" uid_parent="root" inputs="x:" outputs=".not. x?:"/>
              <Node _name="Property Node" nodeLabel="" link="s" fields="read+Value" type="{LV.String}" uid="4212" uid_parent="root" inputs="error in (no error):" outputs="Value:"/>
              <Control _name="ok" type="bool" buttonText="Off,On" uid="4205" uid_parent="root" value="false" outputs="value:"/>
              <Indicator _name="g" type="array{double}" show="Legend" uid="4206" uid_parent="root" value="[]" inputs="value:"/>
              <Indicator _name="h" type="array{double}" hide="Plot Legend, X Scale" show="Digital Display 3" uid="4207" uid_parent="root" value="[]" inputs="value:"/>
              <Control _name="s" type="string" limits="0,1" uid="4208" uid_parent="root" value="" outputs="value:"/>
              <Control _name="m" type="double" limits=",5" look="Vertical Scrollbar" scale="0,10" uid="4209" uid_parent="root" value="0" outputs="value:"/>
              <Control _name="k" type="double" look="Knob" scale="0,100,20,5,log" uid="4210" uid_parent="root" value="0" outputs="value:"/>
              <Control _name="t" type="double" look="Tank" limits="0,10,0.5" scale="1,1000,10,1,log" uid="4211" uid_parent="root" value="1" outputs="value:"/>
            </VI>
            """).Where(f => f.Code is "buttonTextInvalid" or "nodeLabelInvalid" or "visibleItemUnknown" or "limitsInvalid" or "scaleInvalid").Select(f => $"{f.Code} {f.Uid}").Order().ToArray();
        Assert.Equal(["buttonTextInvalid 4201", "buttonTextInvalid 4202", "limitsInvalid 4208", "nodeLabelInvalid 4203", "nodeLabelInvalid 4204",
                      "scaleInvalid 4209", "scaleInvalid 4210", "visibleItemUnknown 4206"], codes);
    }
}
