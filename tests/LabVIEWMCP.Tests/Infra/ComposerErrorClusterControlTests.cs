using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An error-cluster CONTROL or INDICATOR is NI's own palette object (the user's rule of
/// 2026-12-07): `error in (no error)` / `error out` from vi.lib\errclust.llb, Error In 3D.ctl and
/// Error Out 3D.ctl, harvested whole as parts/fpdco__errClust__{ctl,ind}__Cluster.xml. Composed from
/// generic parts it was the same cluster with a slide switch (an LED as indicator), a numeric and a
/// string stacked in a column. Measured
/// on LabVIEW 2026 that day: the VI is executable, passes an error through (status, code 42,
/// source), the panel shows NI's check-mark status, `code` with its radix and `source` with a
/// scroll bar - also in a project pinned to 21.0. Skips without the bundled interpreter.
/// </summary>
public sealed class ComposerErrorClusterControlTests
{
    private const string Probe = """
        <?xml version="1.0" encoding="UTF-8"?>
        <VI _name="Err.vi" description="Error control probe.">
          <Control _name="error in" conIdx="11" connection="required" description="In." outputs="value:4201.value" type="cluster{bool.status,int32.code,string.source}" uid="4201" uid_parent="root" value="[false,0,]"/>
          <Control _name="other" type="cluster{bool.status,int32.code,string.text}" outputs="value:" uid="4202" uid_parent="root" value="[false,0,]"/>
          <Indicator _name="error out" conIdx="15" connection="recommended" description="Out." inputs="value:4201.value" type="cluster{bool.status,int32.code,string.source}" uid="4299" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    [Fact]
    public async Task Error_clusters_on_the_panel_are_NIs_palette_controls()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "errctl-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "Err.xml");
            var vi = Path.Combine(dir, "Err.vi");
            await File.WriteAllTextAsync(xml, Probe);
            var result = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 120, default);
            Assert.True(result.Written, result.Message);
            Assert.Contains(result.Report, r => r == "Control 'error in' <- vi.lib/errclust.llb/Error In 3D.ctl");
            Assert.Contains(result.Report, r => r == "Indicator 'error out' <- vi.lib/errclust.llb/Error Out 3D.ctl");
            // a cluster of another shape keeps the generic parts
            Assert.DoesNotContain(result.Report, r => r.StartsWith("Control 'other' <- vi.lib/errclust.llb", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData("ctl")]
    [InlineData("ind")]
    public void The_parts_are_NIs_controls_with_the_error_cluster_type(string direction)
    {
        var part = Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "parts",
                                $"fpdco__errClust__{direction}__Cluster.xml");
        var root = System.Xml.Linq.XElement.Load(part);
        Assert.Equal($"fpdco/errClust/{direction}/Cluster", (string?)root.Attribute("key"));
        Assert.StartsWith("vi.lib/errclust.llb/Error ", (string?)root.Attribute("source"));
        var type = root.Element("types")!.Elements("TypeDesc").First();
        Assert.Equal(["status", "code", "source"], type.Elements("TypeDesc").Select(t => (string?)t.Attribute("Label")));
        // one whole object: the cluster with its three fields inside, NI's geometry kept
        Assert.Equal(["stdBool", "stdNum", "stdString"],
            root.Descendants().Select(e => (string?)e.Attribute("class"))
                .Where(c => c is "stdBool" or "stdNum" or "stdString").Order());
    }
}
