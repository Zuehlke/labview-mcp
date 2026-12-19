using System.Xml.Linq;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Issue #208: a control on a TAB CONTROL's page could not be signalled, pressed or asked for its
/// state. Every helper that finds a control by its label collected `Front Panel` -> `Controls[]`,
/// which holds the top-level controls only; a control on a page is in `TabControl.Pages` ->
/// `Page.Controls on Page[]`. Search 1D Array answered -1, Index Array an invalid refnum, and the
/// Class Name node Error 1055 - "not a control on the panel". Each helper now walks the panel's
/// controls breadth-first and appends every tab control's page controls (NI's own
/// `exnSharedSub get all control refnums.vi` uses the same two properties), top-level first, so a
/// top-level label still wins over a page control of the same name.
///
/// Measured after the fix on LabVIEW 2026 with a copy of NI's `Programmatically Manipulate a Tab
/// Control.vi`: `Knob` on "First Page" signalled 7 and read back 7, `Knob@Disabled` Enabled and
/// `Knob@Visible` TRUE; lvai_run_vi_and_read_values with runForMs signalled it and listed 15
/// controls under `disabled` (12 before, `Knob`, `Tank`, `Waveform Chart` missing); a press of the
/// latched top-level `Shared Button` still went through the focus helper.
///
/// The same repro found a second gap: `Knob` is a numeric of class `Knob`, not `Digital`, so its
/// signal fell to Unflatten From XML and answered Error 1103. Knob, Dial, Gauge and Meter are class
/// `Knob`; Slide, Tank and Thermometer `Slide`.
/// </summary>
public sealed class TabPageControlsTests
{
    [Theory]
    [InlineData(RunningViTools.SignalHelperFileName, 1)]
    [InlineData(RunningViTools.FocusHelperFileName, 1)]
    [InlineData(RunningViTools.PropsHelperFileName, 1)]
    [InlineData(RunTools.TimedHelperAixmlFileName, 2)]
    public void Every_label_lookup_descends_into_tab_control_pages(string helper, int panelReads)
    {
        var root = XElement.Load(Path.Combine(RepoTree.Root, "scripts", helper));
        var panelControls = root.Descendants("Node")
            .Where(n => (string?)n.Attribute("fields") == "read+Controls[]" && (string?)n.Attribute("type") == "{LV.Panel}")
            .ToList();
        Assert.Equal(panelReads, panelControls.Count);

        foreach (var node in panelControls)
        {
            var net = ((string)node.Attribute("outputs")!).Split(',')
                .Single(o => o.StartsWith("Controls[]:", StringComparison.Ordinal))["Controls[]:".Length..];
            // the raw top-level list feeds ONE thing: the seed of the descent's shift register
            var readers = root.Descendants()
                .Where(e => ((string?)e.Attribute("inputs") ?? "").Split(',').Any(i => i.EndsWith(":" + net, StringComparison.Ordinal)))
                .ToList();
            var seed = Assert.Single(readers);
            Assert.Equal("Left", seed.Name.LocalName);
            var loop = seed.Parent!.Parent!;
            Assert.Equal("While Loop", (string?)loop.Attribute("_name"));
            Assert.Contains(loop.Descendants("Node"), n => (string?)n.Attribute("fields") == "read+Pages"
                                                         && (string?)n.Attribute("type") == "{LV.TabControl}");
            Assert.Contains(loop.Descendants("Node"), n => (string?)n.Attribute("fields") == "read+Controls on Page[]"
                                                         && (string?)n.Attribute("type") == "{LV.Page}");
            Assert.Contains(loop.Descendants("CaseFrame"), f => (string?)f.Attribute("selector") == "\"TabControl\"");
        }
    }

    [Theory]
    [InlineData(RunTools.TimedHelperAixmlFileName)]
    [InlineData(RunningViTools.SignalHelperFileName)]
    public void Both_signal_helpers_convert_every_numeric_class_to_its_number(string helper)
    {
        var root = XElement.Load(Path.Combine(RepoTree.Root, "scripts", helper));
        var frame = root.Descendants("CaseFrame")
            .Single(f => ((string?)f.Attribute("selector") ?? "").Contains("\"Digital\"", StringComparison.Ordinal));
        var selector = (string)frame.Attribute("selector")!;
        foreach (var cls in new[] { "Digital", "Knob", "Slide" })
            Assert.Contains($"\"{cls}\"", selector);
        Assert.Contains(frame.Descendants("Node"), n => (string?)n.Attribute("_name") == "Fract/Exp String To Number");
    }

    /// <summary>
    /// A TAB CONTROL's value is its page: `Inner Tab` = "Page 2" answered Error 1103 (Unflatten From
    /// XML), because Class Name `TabControl` had no frame. It is looked up among the pages' labels,
    /// else read as a number, as a ring or enum is. Measured: "Page 2" and "Second Page" switched
    /// the page, "1" too.
    /// </summary>
    [Theory]
    [InlineData(RunTools.TimedHelperAixmlFileName)]
    [InlineData(RunningViTools.SignalHelperFileName)]
    public void Both_signal_helpers_convert_a_tab_control_by_page_label_or_number(string helper)
    {
        var root = XElement.Load(Path.Combine(RepoTree.Root, "scripts", helper));
        var frame = root.Descendants("CaseFrame").Single(f => (string?)f.Attribute("selector") == "\"TabControl\""
                                                            && f.Parent!.Parent!.Name.LocalName == "Structure"
                                                            && (string?)f.Parent.Parent.Attribute("_name") == "For Loop"
                                                            && f.Descendants("Node").Any(n => (string?)n.Attribute("fields") == "read+Page Label"));
        var nodes = frame.Descendants("Node").Select(n => (string?)n.Attribute("_name")).ToList();
        Assert.Contains("Search 1D Array", nodes);
        Assert.Contains("Decimal String To Number", nodes);   // a whole number, else error 1 (issue #263)
        Assert.Contains("To Variant", nodes);
        Assert.DoesNotContain("Unflatten From XML", nodes);
    }
}
