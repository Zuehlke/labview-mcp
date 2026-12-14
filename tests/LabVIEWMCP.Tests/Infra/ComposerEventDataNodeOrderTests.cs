using System.Xml.Linq;
using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An event frame's Event Data Node is the FIRST node of the frame's diagram after its sRN - in
/// every frame of 40 LabVIEW-saved NI examples and the ATM's DQMH Main (2026-12-14). The composer
/// appended it after the frame's primitives; LabVIEW drew it on the left border but let it be
/// dragged freely into the frame (a user's report, 2026-12-14). The probe's frame has NO data node
/// in the AIXML, so the composer synthesises one after every other node of the frame (index 2
/// before the fix, measured); the composed heap must have it at index 1.
/// SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerEventDataNodeOrderTests
{
    private const string Probe = """
        <VI _name="Data Node Probe.vi" description="An event frame whose Event Data Node the composer synthesises.">
          <Structure _name="While Loop" count="4210.value" uid="4210" uid_parent="root">
            <Structure _name="Event Structure" uid="4220" uid_parent="4210">
              <Tunnel _id="In1" inputs="value:4210.value" uid="4221" uid_parent="4220" />
              <CaseFrame selector=" Timeout " uid="4222" uid_parent="4220">
                <Tunnel _id="In1" outputs="value:4223.value" uid="4223" uid_parent="4222" />
                <Node _name="Increment" inputs="x:4223.value" outputs="x+1:4225.x+1" uid="4225" uid_parent="4222" />
                <Indicator _name="Count" inputs="value:4225.x+1" type="int32" uid="4226" uid_parent="4222" value="0" />
                <Constant _name="Done" outputs="value:4227.value" type="bool" uid="4227" uid_parent="4222" value="true" />
                <Tunnel _id="Out1" inputs="value:4227.value" uid="4228" uid_parent="4222" />
              </CaseFrame>
              <Tunnel _id="Out1" outputs="value:4231.value" uid="4231" uid_parent="4220" />
            </Structure>
            <Condition inputs="value:4231.value" uid="4235" uid_parent="4210" value="stop" />
          </Structure>
        </VI>
        """;

    [Fact]
    public async Task The_event_data_node_follows_the_frames_sRN()
    {
        var setup = AixmlComposer.Locate(out _);
        var bundle = PyLabview.Locate();
        if (setup is null || bundle is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "evdatanode-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            var vi = Path.Combine(dir, "Data Node Probe.vi");
            await File.WriteAllTextAsync(xml, Probe);
            var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
            Assert.True(composed.Written, composed.Message);

            Directory.CreateDirectory(Path.Combine(dir, "x"));
            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-x", "-i", vi, "-m", Path.Combine(dir, "x", "DataNodeProbe.xml")], 120, default);
            Assert.True(extract.ExitCode == 0, extract.StdErr);
            var heap = XElement.Load(Directory.GetFiles(Path.Combine(dir, "x"), "*_BDHb.xml").Single());
            var classOf = heap.Descendants("SL__arrayElement")
                .Where(e => e.Attribute("class") is not null && e.Attribute("uid") is not null)
                .GroupBy(e => (string)e.Attribute("uid")!)
                .ToDictionary(g => g.Key, g => (string)g.First().Attribute("class")!);
            var frame = heap.Descendants("nodeList")
                .Select(l => l.Elements().Select(e => (string?)e.Attribute("class")
                    ?? classOf.GetValueOrDefault((string?)e.Attribute("uid") ?? "")).ToList())
                .Single(l => l.Contains("eventDataNode"));
            Assert.True(frame.Count > 2, string.Join(",", frame));
            Assert.Equal("sRN", frame[0]);
            Assert.Equal("eventDataNode", frame[1]);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
