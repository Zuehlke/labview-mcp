using System.Xml.Linq;
using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A user-event and a notifier refnum as a subVI's CONTROL. The composer refused both by name
/// until 2026-10-16, so the two LayoutCheck subVIs that take them went to NI's service; then,
/// composed from the queue-refnum path, the first build killed LabVIEW on load - "Insane
/// FrontPanelDataController ... termList n=0", DAbort - because the part's fPDCO carried no
/// termListLength, and the data element inside the refnum kept the visible flags of the panel it
/// was cut from. Measured afterwards: the LayoutCheck build composed all nine VIs, every one
/// executable, the run green. SKIPS where the bundled interpreter is missing, as the other
/// composer tests do.
/// </summary>
public sealed class PylabviewRefnumControlTests
{
    private const string Probe = """
        <VI _name="Refnum Probe.vi" description="User-event and notifier refnums as subVI controls.">
          <Control _name="Event In" conIdx="0" connection="recommended" outputs="value:4201.v" type="ref{UserEvent}{array.2{double}.Samples}" uid="4201" uid_parent="root" value=""/>
          <Control _name="Notifier In" conIdx="1" connection="recommended" outputs="value:4202.v" type="ref{Notifier}{bool.Done}" uid="4202" uid_parent="root" value=""/>
          <Indicator _name="Event Out" conIdx="2" connection="recommended" inputs="value:4201.v" type="ref{UserEvent}{array.2{double}.Samples}" uid="4203" uid_parent="root" value=""/>
          <Indicator _name="Notifier Out" conIdx="3" connection="recommended" inputs="value:4202.v" type="ref{Notifier}{bool.Done}" uid="4204" uid_parent="root" value=""/>
        </VI>
        """;

    [Fact]
    public async Task User_event_and_notifier_refnum_controls_compose_with_a_terminal_list()
    {
        var setup = AixmlComposer.Locate(out _);
        var bundle = PyLabview.Locate();
        if (setup is null || bundle is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "refctl-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "x"));
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            var vi = Path.Combine(dir, "Refnum Probe.vi");
            await File.WriteAllTextAsync(xml, Probe);
            var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
            Assert.True(composed.Written, composed.Message);
            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-x", "-i", vi, "-m", Path.Combine(dir, "x", "RefnumProbe.xml")], 120, default);
            Assert.True(extract.ExitCode == 0, extract.StdErr);
            var panel = XElement.Load(Directory.GetFiles(Path.Combine(dir, "x"), "*_FPHb.xml").Single());

            Assert.Equal(4, panel.Descendants().Count(e => (string?)e.Attribute("class") == "stdRefNum"));
            var controllers = panel.Descendants().Where(e => (string?)e.Attribute("class") == "fPDCO").ToList();
            Assert.Equal(4, controllers.Count);
            Assert.All(controllers, c => Assert.Equal("1", c.Element("termListLength")?.Value));

            // the notifier's bool sits INSIDE the refnum: hidden, as LabVIEW keeps it
            var inner = panel.Descendants().Where(e => (string?)e.Attribute("class") == "stdBool").ToList();
            Assert.Equal(2, inner.Count);
            Assert.All(inner, b => Assert.Equal(0x38, int.Parse(b.Element("objFlags")!.Value) & 0x38));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private const string NetProbe = """
        <VI _name="Net Refnum Probe.vi" description="TCP and UDP connection refnums as controls, indicators, constants and a cluster element.">
          <Control _name="session in" conIdx="0" connection="recommended" outputs="value:4201.v" type="cluster{uint16{Ethernet,USB}.connection,ref{TCPNetConn}.TCP connection,int32.timeout ms}" uid="4201" uid_parent="root" value="[0,,5000]"/>
          <Control _name="UDP in" conIdx="1" connection="recommended" outputs="value:4202.v" type="ref{UDPNetConn}" uid="4202" uid_parent="root" value=""/>
          <Constant _name="no TCP" outputs="value:4203.v" type="ref{TCPNetConn}" uid="4203" uid_parent="root" value=""/>
          <Constant _name="no UDP" outputs="value:4204.v" type="ref{UDPNetConn}" uid="4204" uid_parent="root" value=""/>
          <Indicator _name="session out" conIdx="2" connection="recommended" inputs="value:4201.v" type="cluster{uint16{Ethernet,USB}.connection,ref{TCPNetConn}.TCP connection,int32.timeout ms}" uid="4211" uid_parent="root" value="[0,,0]"/>
          <Indicator _name="UDP out" conIdx="3" connection="recommended" inputs="value:4202.v" type="ref{UDPNetConn}" uid="4212" uid_parent="root" value=""/>
          <Indicator _name="TCP const out" inputs="value:4203.v" type="ref{TCPNetConn}" uid="4213" uid_parent="root" value=""/>
          <Indicator _name="UDP const out" inputs="value:4204.v" type="ref{UDPNetConn}" uid="4214" uid_parent="root" value=""/>
        </VI>
        """;

    /// <summary>
    /// Issue #197: the wire of a TCP or UDP connection composed, but no type literal reached its
    /// parts - the composer refused `ref{TCPNetConn}`, and the reader wrote `?Refnum.TCPNetConn`
    /// for TCP Listen.vi's terminals, which nothing composed again. Measured in LabVIEW 2026
    /// (suite t241, also as a 2025 file): executable, a UDP connection opened into a session
    /// cluster and closed from it with no error.
    /// </summary>
    [Fact]
    public async Task Tcp_and_udp_connection_refnums_compose_and_read_back()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null || PyLabview.Locate() is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "netref-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            var vi = Path.Combine(dir, "Net Refnum Probe.vi");
            await File.WriteAllTextAsync(xml, NetProbe);
            var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
            Assert.True(composed.Written, composed.Message);

            var back = Path.Combine(dir, "back.xml");
            var read = await AixmlComposer.ReadAsync(setup, vi, back, 300, default);
            Assert.True(File.Exists(back), read.Message);
            var types = XElement.Load(back).Descendants()
                .Where(e => e.Attribute("_name") is not null && e.Attribute("type") is not null)
                .ToDictionary(e => (string)e.Attribute("_name")!, e => (string)e.Attribute("type")!);

            Assert.Equal("ref{UDPNetConn}", types["UDP in"]);
            Assert.Equal("ref{TCPNetConn}", types["no TCP"]);
            Assert.Equal("ref{UDPNetConn}", types["UDP const out"]);
            Assert.Equal("cluster{uint16{Ethernet,USB}.connection,ref{TCPNetConn}.TCP connection,int32.timeout ms}",
                         types["session in"]);
            Assert.DoesNotContain(types.Values, t => t.StartsWith('?'));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
